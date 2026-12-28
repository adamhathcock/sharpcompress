using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace SharpCompress.Compressors.Rar.VM;

internal sealed class RarVM : BitInput
{
    //private void  InitBlock()
    //{
    //    Mem.set_Renamed(offset + 0, Byte.valueOf((sbyte) (value_Renamed & 0xff)));
    //    Mem.set_Renamed(offset + 1, Byte.valueOf((sbyte) ((Utility.URShift(value_Renamed, 8)) & 0xff)));
    //    Mem.set_Renamed(offset + 2, Byte.valueOf((sbyte) ((Utility.URShift(value_Renamed, 16)) & 0xff)));
    //    Mem.set_Renamed(offset + 3, Byte.valueOf((sbyte) ((Utility.URShift(value_Renamed, 24)) & 0xff)));

    //}
    internal byte[] Mem => _memory.NotNull();

    private byte[]? _memory = RarBuffer.RentCleared(VM_MEMSIZE + 4);

    public const int VM_MEMSIZE = 0x40000;

    //UPGRADE_NOTE: Final was removed from the declaration of 'VM_MEMMASK '. "ms-help://MS.VSCC.v80/dv_commoner/local/redirect.htm?index='!DefaultContextWindowIndex'&keyword='jlca1003'"
    public static readonly int VM_MEMMASK = (VM_MEMSIZE - 1);

    public const int VM_GLOBALMEMADDR = 0x3C000;

    public const int VM_GLOBALMEMSIZE = 0x2000;

    public const int VM_FIXEDGLOBALSIZE = 64;

    // unrar: MAX3_UNPACK_CHANNELS
    private const int MAX3_UNPACK_CHANNELS = 1024;

    private const int regCount = 8;
    private static readonly VMStandardFilterSignature[] StandardFilterSignatures =
    {
        new(53, 0xad576887, VMStandardFilters.VMSF_E8),
        new(57, 0x3cd7e57e, VMStandardFilters.VMSF_E8E9),
        new(120, 0x3769893f, VMStandardFilters.VMSF_ITANIUM),
        new(29, 0x0e06077d, VMStandardFilters.VMSF_DELTA),
        new(149, 0x1c2c5dc8, VMStandardFilters.VMSF_RGB),
        new(216, 0xbc85e701, VMStandardFilters.VMSF_AUDIO),
        new(40, 0x46b9c560, VMStandardFilters.VMSF_UPCASE),
    };

    private readonly int[] R = new int[regCount];

    private VMFlags flags;

    private int maxOpCount = 25000000;

    private int codeSize;

    private int IP;

    internal RarVM() { }

    public override void Dispose()
    {
        base.Dispose();
        if (_memory is null)
        {
            return;
        }
        ArrayPool<byte>.Shared.Return(_memory);
        _memory = null;
    }

    private bool IsVMMem(byte[] mem) => Mem == mem;

    private int GetValue(bool byteMode, byte[] mem, int offset)
    {
        if (byteMode)
        {
            if (IsVMMem(mem))
            {
                return (mem[offset]);
            }
            return (mem[offset] & 0xff);
        }
        if (IsVMMem(mem))
        {
            return BinaryPrimitives.ReadInt32LittleEndian(mem.AsSpan(offset));
        }
        return BinaryPrimitives.ReadInt32BigEndian(mem.AsSpan(offset));
    }

    private void SetValue(bool byteMode, byte[] mem, int offset, int value)
    {
        if (byteMode)
        {
            if (IsVMMem(mem))
            {
                mem[offset] = (byte)value;
            }
            else
            {
                mem[offset] = (byte)((mem[offset] & 0x00) | (byte)(value & 0xff));
            }
        }
        else
        {
            if (IsVMMem(mem))
            {
                BinaryPrimitives.WriteInt32LittleEndian(mem.AsSpan(offset), value);
            }
            else
            {
                BinaryPrimitives.WriteInt32BigEndian(mem.AsSpan(offset), value);
            }
        }

        // #define SET_VALUE(ByteMode,Addr,Value) SetValue(ByteMode,(uint
        // *)Addr,Value)
    }

    internal void SetLowEndianValue(List<byte> mem, int offset, int value)
    {
        mem[offset + 0] = (byte)(value & 0xff);
        mem[offset + 1] = (byte)(Utility.URShift(value, 8) & 0xff);
        mem[offset + 2] = (byte)(Utility.URShift(value, 16) & 0xff);
        mem[offset + 3] = (byte)(Utility.URShift(value, 24) & 0xff);
    }

    private int GetOperand(VMPreparedOperand cmdOp)
    {
        var ret = 0;
        if (cmdOp.Type == VMOpType.VM_OPREGMEM)
        {
            var pos = (cmdOp.Offset + cmdOp.Base) & VM_MEMMASK;
            ret = BinaryPrimitives.ReadInt32LittleEndian(Mem.AsSpan(pos));
        }
        else
        {
            var pos = cmdOp.Offset;
            ret = BinaryPrimitives.ReadInt32LittleEndian(Mem.AsSpan(pos));
        }
        return ret;
    }

    public void execute(VMPreparedProgram prg)
    {
        for (var i = 0; i < prg.InitR.Length; i++)
        // memcpy(R,Prg->InitR,sizeof(Prg->InitR));
        {
            R[i] = prg.InitR[i];
        }

        var globalSize = Math.Min(prg.GlobalData.Count, VM_GLOBALMEMSIZE) & 0xffFFffFF;
        if (globalSize != 0)
        {
            for (var i = 0; i < globalSize; i++)
            // memcpy(Mem+VM_GLOBALMEMADDR,&Prg->GlobalData[0],GlobalSize);
            {
                Mem[VM_GLOBALMEMADDR + i] = prg.GlobalData[i];
            }
        }
        var staticSize = Math.Min(prg.StaticData.Count, VM_GLOBALMEMSIZE - globalSize) & 0xffFFffFF;
        if (staticSize != 0)
        {
            for (var i = 0; i < staticSize; i++)
            // memcpy(Mem+VM_GLOBALMEMADDR+GlobalSize,&Prg->StaticData[0],StaticSize);
            {
                Mem[VM_GLOBALMEMADDR + (int)globalSize + i] = prg.StaticData[i];
            }
        }
        R[7] = VM_MEMSIZE;
        flags = 0;

        //UPGRADE_NOTE: There is an untranslated Statement.  Please refer to original code. "ms-help://MS.VSCC.v80/dv_commoner/local/redirect.htm?index='!DefaultContextWindowIndex'&keyword='jlca1153'"
        var preparedCode = prg.AltCommands.Count != 0 ? prg.AltCommands : prg.Commands;

        if (!ExecuteCode(preparedCode, prg.CommandCount))
        {
            preparedCode[0].OpCode = VMCommands.VM_RET;
        }
        var newBlockPos = GetValue(false, Mem, VM_GLOBALMEMADDR + 0x20) & VM_MEMMASK;
        var newBlockSize = GetValue(false, Mem, VM_GLOBALMEMADDR + 0x1c) & VM_MEMMASK;
        if ((newBlockPos + newBlockSize) >= VM_MEMSIZE)
        {
            newBlockPos = 0;
            newBlockSize = 0;
        }

        prg.FilteredDataOffset = newBlockPos;
        prg.FilteredDataSize = newBlockSize;

        prg.GlobalData.Clear();

        var dataSize = Math.Min(
            GetValue(false, Mem, VM_GLOBALMEMADDR + 0x30),
            VM_GLOBALMEMSIZE - VM_FIXEDGLOBALSIZE
        );
        if (dataSize != 0)
        {
            //prg.GlobalData.Clear();
            // ->GlobalData.Add(dataSize+VM_FIXEDGLOBALSIZE);
            prg.GlobalData.Capacity = dataSize + VM_FIXEDGLOBALSIZE;
            for (var i = 0; i < dataSize + VM_FIXEDGLOBALSIZE; i++)
            // memcpy(&Prg->GlobalData[0],&Mem[VM_GLOBALMEMADDR],DataSize+VM_FIXEDGLOBALSIZE);
            {
                prg.GlobalData.Add(Mem[VM_GLOBALMEMADDR + i]);
            }
        }
    }

    private bool setIP(int ip)
    {
        if ((ip) >= codeSize)
        {
            return (true);
        }

        if (--maxOpCount <= 0)
        {
            return (false);
        }

        IP = ip;
        return true;
    }

    private bool ExecuteCode(List<VMPreparedCommand> preparedCode, int cmdCount)
    {
        maxOpCount = 25000000;
        codeSize = cmdCount;
        IP = 0;

        while (true)
        {
            var cmd = preparedCode[IP];
            var op1 = GetOperand(cmd.Op1);
            var op2 = GetOperand(cmd.Op2);
            switch (cmd.OpCode)
            {
                case VMCommands.VM_MOV:
                    SetValue(cmd.IsByteMode, Mem, op1, GetValue(cmd.IsByteMode, Mem, op2));

                    // SET_VALUE(Cmd->ByteMode,Op1,GET_VALUE(Cmd->ByteMode,Op2));
                    break;

                case VMCommands.VM_MOVB:
                    SetValue(true, Mem, op1, GetValue(true, Mem, op2));
                    break;

                case VMCommands.VM_MOVD:
                    SetValue(false, Mem, op1, GetValue(false, Mem, op2));
                    break;

                case VMCommands.VM_CMP:
                    {
                        var value1 = (VMFlags)GetValue(cmd.IsByteMode, Mem, op1);
                        var result = value1 - GetValue(cmd.IsByteMode, Mem, op2);

                        if (result == 0)
                        {
                            flags = VMFlags.VM_FZ;
                        }
                        else
                        {
                            flags = (VMFlags)(
                                (result > value1) ? 1 : 0 | (int)(result & VMFlags.VM_FS)
                            );
                        }
                    }
                    break;

                case VMCommands.VM_CMPB:
                    {
                        var value1 = (VMFlags)GetValue(true, Mem, op1);
                        var result = value1 - GetValue(true, Mem, op2);
                        if (result == 0)
                        {
                            flags = VMFlags.VM_FZ;
                        }
                        else
                        {
                            flags = (VMFlags)(
                                (result > value1) ? 1 : 0 | (int)(result & VMFlags.VM_FS)
                            );
                        }
                    }
                    break;

                case VMCommands.VM_CMPD:
                    {
                        var value1 = (VMFlags)GetValue(false, Mem, op1);
                        var result = value1 - GetValue(false, Mem, op2);
                        if (result == 0)
                        {
                            flags = VMFlags.VM_FZ;
                        }
                        else
                        {
                            flags = (VMFlags)(
                                (result > value1) ? 1 : 0 | (int)(result & VMFlags.VM_FS)
                            );
                        }
                    }
                    break;

                case VMCommands.VM_ADD:
                    {
                        var value1 = GetValue(cmd.IsByteMode, Mem, op1);
                        var result = (int)(
                            ((value1 + (long)GetValue(cmd.IsByteMode, Mem, op2)))
                            & unchecked((int)0xffffffff)
                        );
                        if (cmd.IsByteMode)
                        {
                            result &= 0xff;
                            flags = (VMFlags)(
                                (result < value1)
                                    ? 1
                                    : 0
                                        | (
                                            result == 0
                                                ? (int)VMFlags.VM_FZ
                                                : (((result & 0x80) != 0) ? (int)VMFlags.VM_FS : 0)
                                        )
                            );

                            // Flags=(Result<Value1)|(Result==0 ? VM_FZ:((Result&0x80) ?
                            // VM_FS:0));
                        }
                        else
                        {
                            flags = (VMFlags)(
                                (result < value1)
                                    ? 1
                                    : 0
                                        | (
                                            result == 0
                                                ? (int)VMFlags.VM_FZ
                                                : (result & (int)VMFlags.VM_FS)
                                        )
                            );
                        }
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_ADDB:
                    SetValue(
                        true,
                        Mem,
                        op1,
                        (int)(
                            GetValue(true, Mem, op1)
                            & (0xFFffFFff + GetValue(true, Mem, op2))
                            & unchecked((int)0xFFffFFff)
                        )
                    );
                    break;

                case VMCommands.VM_ADDD:
                    SetValue(
                        false,
                        Mem,
                        op1,
                        (int)(
                            GetValue(false, Mem, op1)
                            & (0xFFffFFff + GetValue(false, Mem, op2))
                            & unchecked((int)0xFFffFFff)
                        )
                    );
                    break;

                case VMCommands.VM_SUB:
                    {
                        var value1 = GetValue(cmd.IsByteMode, Mem, op1);
                        var result = (int)(
                            value1
                            & (0xffFFffFF - GetValue(cmd.IsByteMode, Mem, op2))
                            & unchecked((int)0xFFffFFff)
                        );
                        flags = (VMFlags)(
                            (result == 0)
                                ? (int)VMFlags.VM_FZ
                                : ((result > value1) ? 1 : 0 | (result & (int)VMFlags.VM_FS))
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result); // (Cmd->ByteMode,Op1,Result);
                    }
                    break;

                case VMCommands.VM_SUBB:
                    SetValue(
                        true,
                        Mem,
                        op1,
                        (int)(
                            GetValue(true, Mem, op1)
                            & (0xFFffFFff - GetValue(true, Mem, op2))
                            & unchecked((int)0xFFffFFff)
                        )
                    );
                    break;

                case VMCommands.VM_SUBD:
                    SetValue(
                        false,
                        Mem,
                        op1,
                        (int)(
                            GetValue(false, Mem, op1)
                            & (0xFFffFFff - GetValue(false, Mem, op2))
                            & unchecked((int)0xFFffFFff)
                        )
                    );
                    break;

                case VMCommands.VM_JZ:
                    if ((flags & VMFlags.VM_FZ) != 0)
                    {
                        setIP(GetValue(false, Mem, op1));
                        continue;
                    }
                    break;

                case VMCommands.VM_JNZ:
                    if ((flags & VMFlags.VM_FZ) == 0)
                    {
                        setIP(GetValue(false, Mem, op1));
                        continue;
                    }
                    break;

                case VMCommands.VM_INC:
                    {
                        var result = (int)(GetValue(cmd.IsByteMode, Mem, op1) & (0xFFffFFffL + 1L));
                        if (cmd.IsByteMode)
                        {
                            result &= 0xff;
                        }

                        SetValue(cmd.IsByteMode, Mem, op1, result);
                        flags = (VMFlags)(
                            result == 0 ? (int)VMFlags.VM_FZ : result & (int)VMFlags.VM_FS
                        );
                    }
                    break;

                case VMCommands.VM_INCB:
                    SetValue(true, Mem, op1, (int)(GetValue(true, Mem, op1) & (0xFFffFFffL + 1L)));
                    break;

                case VMCommands.VM_INCD:
                    SetValue(
                        false,
                        Mem,
                        op1,
                        (int)(GetValue(false, Mem, op1) & (0xFFffFFffL + 1L))
                    );
                    break;

                case VMCommands.VM_DEC:
                    {
                        var result = (int)(GetValue(cmd.IsByteMode, Mem, op1) & (0xFFffFFff - 1));
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                        flags = (VMFlags)(
                            result == 0 ? (int)VMFlags.VM_FZ : result & (int)VMFlags.VM_FS
                        );
                    }
                    break;

                case VMCommands.VM_DECB:
                    SetValue(true, Mem, op1, (int)(GetValue(true, Mem, op1) & (0xFFffFFff - 1)));
                    break;

                case VMCommands.VM_DECD:
                    SetValue(false, Mem, op1, (int)(GetValue(false, Mem, op1) & (0xFFffFFff - 1)));
                    break;

                case VMCommands.VM_JMP:
                    setIP(GetValue(false, Mem, op1));
                    continue;

                case VMCommands.VM_XOR:
                    {
                        var result =
                            GetValue(cmd.IsByteMode, Mem, op1) ^ GetValue(cmd.IsByteMode, Mem, op2);
                        flags = (VMFlags)(
                            result == 0 ? (int)VMFlags.VM_FZ : result & (int)VMFlags.VM_FS
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_AND:
                    {
                        var result =
                            GetValue(cmd.IsByteMode, Mem, op1) & GetValue(cmd.IsByteMode, Mem, op2);
                        flags = (VMFlags)(
                            result == 0 ? (int)VMFlags.VM_FZ : result & (int)VMFlags.VM_FS
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_OR:
                    {
                        var result =
                            GetValue(cmd.IsByteMode, Mem, op1) | GetValue(cmd.IsByteMode, Mem, op2);
                        flags = (VMFlags)(
                            result == 0 ? (int)VMFlags.VM_FZ : result & (int)VMFlags.VM_FS
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_TEST:
                    {
                        var result =
                            GetValue(cmd.IsByteMode, Mem, op1) & GetValue(cmd.IsByteMode, Mem, op2);
                        flags = (VMFlags)(
                            result == 0 ? (int)VMFlags.VM_FZ : result & (int)VMFlags.VM_FS
                        );
                    }
                    break;

                case VMCommands.VM_JS:
                    if ((flags & VMFlags.VM_FS) != 0)
                    {
                        setIP(GetValue(false, Mem, op1));
                        continue;
                    }
                    break;

                case VMCommands.VM_JNS:
                    if ((flags & VMFlags.VM_FS) == 0)
                    {
                        setIP(GetValue(false, Mem, op1));
                        continue;
                    }
                    break;

                case VMCommands.VM_JB:
                    if ((flags & VMFlags.VM_FC) != 0)
                    {
                        setIP(GetValue(false, Mem, op1));
                        continue;
                    }
                    break;

                case VMCommands.VM_JBE:
                    if ((flags & (VMFlags.VM_FC | VMFlags.VM_FZ)) != 0)
                    {
                        setIP(GetValue(false, Mem, op1));
                        continue;
                    }
                    break;

                case VMCommands.VM_JA:
                    if ((flags & (VMFlags.VM_FC | VMFlags.VM_FZ)) == 0)
                    {
                        setIP(GetValue(false, Mem, op1));
                        continue;
                    }
                    break;

                case VMCommands.VM_JAE:
                    if ((flags & VMFlags.VM_FC) == 0)
                    {
                        setIP(GetValue(false, Mem, op1));
                        continue;
                    }
                    break;

                case VMCommands.VM_PUSH:
                    R[7] -= 4;
                    SetValue(false, Mem, R[7] & VM_MEMMASK, GetValue(false, Mem, op1));
                    break;

                case VMCommands.VM_POP:
                    SetValue(false, Mem, op1, GetValue(false, Mem, R[7] & VM_MEMMASK));
                    R[7] += 4;
                    break;

                case VMCommands.VM_CALL:
                    R[7] -= 4;
                    SetValue(false, Mem, R[7] & VM_MEMMASK, IP + 1);
                    setIP(GetValue(false, Mem, op1));
                    continue;

                case VMCommands.VM_NOT:
                    SetValue(cmd.IsByteMode, Mem, op1, ~GetValue(cmd.IsByteMode, Mem, op1));
                    break;

                case VMCommands.VM_SHL:
                    {
                        var value1 = GetValue(cmd.IsByteMode, Mem, op1);
                        var value2 = GetValue(cmd.IsByteMode, Mem, op2);
                        var result = value1 << value2;
                        flags = (VMFlags)(
                            (result == 0 ? (int)VMFlags.VM_FZ : (result & (int)VMFlags.VM_FS))
                            | (
                                ((value1 << (value2 - 1)) & unchecked((int)0x80000000)) != 0
                                    ? (int)VMFlags.VM_FC
                                    : 0
                            )
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_SHR:
                    {
                        var value1 = GetValue(cmd.IsByteMode, Mem, op1);
                        var value2 = GetValue(cmd.IsByteMode, Mem, op2);
                        var result = Utility.URShift(value1, value2);
                        flags = (VMFlags)(
                            (result == 0 ? (int)VMFlags.VM_FZ : (result & (int)VMFlags.VM_FS))
                            | ((Utility.URShift(value1, (value2 - 1))) & (int)VMFlags.VM_FC)
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_SAR:
                    {
                        var value1 = GetValue(cmd.IsByteMode, Mem, op1);
                        var value2 = GetValue(cmd.IsByteMode, Mem, op2);
                        var result = value1 >> value2;
                        flags = (VMFlags)(
                            (result == 0 ? (int)VMFlags.VM_FZ : (result & (int)VMFlags.VM_FS))
                            | ((value1 >> (value2 - 1)) & (int)VMFlags.VM_FC)
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_NEG:
                    {
                        var result = -GetValue(cmd.IsByteMode, Mem, op1);
                        flags = (VMFlags)(
                            result == 0
                                ? (int)VMFlags.VM_FZ
                                : (int)VMFlags.VM_FC | (result & (int)VMFlags.VM_FS)
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_NEGB:
                    SetValue(true, Mem, op1, -GetValue(true, Mem, op1));
                    break;

                case VMCommands.VM_NEGD:
                    SetValue(false, Mem, op1, -GetValue(false, Mem, op1));
                    break;

                case VMCommands.VM_PUSHA:
                    {
                        for (int i = 0, SP = R[7] - 4; i < regCount; i++, SP -= 4)
                        {
                            SetValue(false, Mem, SP & VM_MEMMASK, R[i]);
                        }
                        R[7] -= regCount * 4;
                    }
                    break;

                case VMCommands.VM_POPA:
                    {
                        for (int i = 0, SP = R[7]; i < regCount; i++, SP += 4)
                        {
                            R[7 - i] = GetValue(false, Mem, SP & VM_MEMMASK);
                        }
                    }
                    break;

                case VMCommands.VM_PUSHF:
                    R[7] -= 4;
                    SetValue(false, Mem, R[7] & VM_MEMMASK, (int)flags);
                    break;

                case VMCommands.VM_POPF:
                    flags = (VMFlags)GetValue(false, Mem, R[7] & VM_MEMMASK);
                    R[7] += 4;
                    break;

                case VMCommands.VM_MOVZX:
                    SetValue(false, Mem, op1, GetValue(true, Mem, op2));
                    break;

                case VMCommands.VM_MOVSX:
                    SetValue(false, Mem, op1, (byte)GetValue(true, Mem, op2));
                    break;

                case VMCommands.VM_XCHG:
                    {
                        var value1 = GetValue(cmd.IsByteMode, Mem, op1);
                        SetValue(cmd.IsByteMode, Mem, op1, GetValue(cmd.IsByteMode, Mem, op2));
                        SetValue(cmd.IsByteMode, Mem, op2, value1);
                    }
                    break;

                case VMCommands.VM_MUL:
                    {
                        var result = (int)(
                            (
                                GetValue(cmd.IsByteMode, Mem, op1)
                                & (0xFFffFFff * GetValue(cmd.IsByteMode, Mem, op2))
                                & unchecked((int)0xFFffFFff)
                            ) & unchecked((int)0xFFffFFff)
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_DIV:
                    {
                        var divider = GetValue(cmd.IsByteMode, Mem, op2);
                        if (divider != 0)
                        {
                            var result = GetValue(cmd.IsByteMode, Mem, op1) / divider;
                            SetValue(cmd.IsByteMode, Mem, op1, result);
                        }
                    }
                    break;

                case VMCommands.VM_ADC:
                    {
                        var value1 = GetValue(cmd.IsByteMode, Mem, op1);
                        var FC = (int)(flags & VMFlags.VM_FC);
                        var result = (int)(
                            value1
                            & (0xFFffFFff + GetValue(cmd.IsByteMode, Mem, op2))
                            & (0xFFffFFff + FC)
                            & unchecked((int)0xFFffFFff)
                        );
                        if (cmd.IsByteMode)
                        {
                            result &= 0xff;
                        }

                        flags = (VMFlags)(
                            (result < value1 || result == value1 && FC != 0)
                                ? 1
                                : 0
                                    | (
                                        result == 0
                                            ? (int)VMFlags.VM_FZ
                                            : (result & (int)VMFlags.VM_FS)
                                    )
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_SBB:
                    {
                        var value1 = GetValue(cmd.IsByteMode, Mem, op1);
                        var FC = (int)(flags & VMFlags.VM_FC);
                        var result = (int)(
                            value1
                            & (0xFFffFFff - GetValue(cmd.IsByteMode, Mem, op2))
                            & (0xFFffFFff - FC)
                            & unchecked((int)0xFFffFFff)
                        );
                        if (cmd.IsByteMode)
                        {
                            result &= 0xff;
                        }
                        flags = (VMFlags)(
                            (result > value1 || result == value1 && FC != 0)
                                ? 1
                                : 0
                                    | (
                                        result == 0
                                            ? (int)VMFlags.VM_FZ
                                            : (result & (int)VMFlags.VM_FS)
                                    )
                        );
                        SetValue(cmd.IsByteMode, Mem, op1, result);
                    }
                    break;

                case VMCommands.VM_RET:
                    if (R[7] >= VM_MEMSIZE)
                    {
                        return (true);
                    }
                    setIP(GetValue(false, Mem, R[7] & VM_MEMMASK));
                    R[7] += 4;
                    continue;

                case VMCommands.VM_STANDARD:
                    ExecuteStandardFilter((VMStandardFilters)(cmd.Op1.Data));
                    break;

                case VMCommands.VM_PRINT:
                    break;
            }
            IP++;
            --maxOpCount;
        }
    }

    public void prepare(ReadOnlySpan<byte> code, VMPreparedProgram prg)
    {
        // Archive bytes may select a built-in filter, never supply VM instructions.
        // Reject unknown filters before emitting potentially unfiltered file data.
        var filter = IsStandardFilter(code);
        if (filter == VMStandardFilters.VMSF_NONE)
        {
            throw new NotSupportedException("Custom RAR VM filters are not supported.");
        }

        prg.Commands.Clear();
        prg.Commands.Add(
            new VMPreparedCommand
            {
                OpCode = VMCommands.VM_STANDARD,
                Op1 = { Type = VMOpType.VM_OPNONE, Data = (int)filter },
                Op2 = { Type = VMOpType.VM_OPNONE },
            }
        );
        prg.Commands.Add(
            new VMPreparedCommand
            {
                OpCode = VMCommands.VM_RET,
                Op1 = { Type = VMOpType.VM_OPNONE },
                Op2 = { Type = VMOpType.VM_OPNONE },
            }
        );
        prg.CommandCount = prg.Commands.Count;
    }

    internal static int ReadData(BitInput rarVM)
    {
        var data = rarVM.GetBits();
        switch (data & 0xc000)
        {
            case 0:
                rarVM.AddBits(6);
                return ((data >> 10) & 0xf);

            case 0x4000:
                if ((data & 0x3c00) == 0)
                {
                    data = unchecked((int)0xffffff00) | ((data >> 2) & 0xff);
                    rarVM.AddBits(14);
                }
                else
                {
                    data = (data >> 6) & 0xff;
                    rarVM.AddBits(10);
                }
                return (data);

            case 0x8000:
                rarVM.AddBits(2);
                data = rarVM.GetBits();
                rarVM.AddBits(16);
                return (data);

            default:
                rarVM.AddBits(2);
                data = (rarVM.GetBits() << 16);
                rarVM.AddBits(16);
                data |= rarVM.GetBits();
                rarVM.AddBits(16);
                return (data);
        }
    }

    private VMStandardFilters IsStandardFilter(ReadOnlySpan<byte> code)
    {
        byte xorSum = 0;
        foreach (var value in code)
        {
            xorSum ^= value;
        }
        if (xorSum != 0)
        {
            return VMStandardFilters.VMSF_NONE;
        }

        var CodeCRC = RarCRC.CheckCrc(0xffffffff, code, 0, code.Length) ^ 0xffffffff;
        for (var i = 0; i < StandardFilterSignatures.Length; i++)
        {
            if (
                StandardFilterSignatures[i].CRC == CodeCRC
                && StandardFilterSignatures[i].Length == code.Length
            )
            {
                return (StandardFilterSignatures[i].Type);
            }
        }
        return (VMStandardFilters.VMSF_NONE);
    }

    private void ExecuteStandardFilter(VMStandardFilters filterType)
    {
        var mem = Mem;
        switch (filterType)
        {
            case VMStandardFilters.VMSF_E8:
            case VMStandardFilters.VMSF_E8E9:
                {
                    var dataSize = R[4];
                    if (dataSize <= 4 || dataSize >= VM_GLOBALMEMADDR)
                    {
                        break;
                    }
                    RarX86Filter.Decode(
                        mem.AsSpan(0, dataSize),
                        (uint)R[6],
                        filterType == VMStandardFilters.VMSF_E8E9,
                        rar5: false
                    );
                }
                break;

            case VMStandardFilters.VMSF_ITANIUM:
                {
                    var dataSize = R[4];
                    long fileOffset = R[6] & unchecked((int)0xFFffFFff);

                    if (dataSize >= VM_GLOBALMEMADDR)
                    {
                        break;
                    }
                    var curPos = 0;

                    //UPGRADE_NOTE: Final was removed from the declaration of 'Masks '. "ms-help://MS.VSCC.v80/dv_commoner/local/redirect.htm?index='!DefaultContextWindowIndex'&keyword='jlca1003'"
                    byte[] Masks = { 4, 4, 6, 6, 0, 0, 7, 7, 4, 4, 0, 0, 4, 4, 0, 0 };
                    fileOffset = Utility.URShift(fileOffset, 4);

                    while (curPos < dataSize - 21)
                    {
                        var Byte = (mem[curPos] & 0x1f) - 0x10;
                        if (Byte >= 0)
                        {
                            var cmdMask = Masks[Byte];
                            if (cmdMask != 0)
                            {
                                for (var i = 0; i <= 2; i++)
                                {
                                    if ((cmdMask & (1 << i)) != 0)
                                    {
                                        var startPos = (i * 41) + 5;
                                        var opType = filterItanium_GetBits(
                                            curPos,
                                            startPos + 37,
                                            4
                                        );
                                        if (opType == 5)
                                        {
                                            var offset = filterItanium_GetBits(
                                                curPos,
                                                startPos + 13,
                                                20
                                            );
                                            filterItanium_SetBits(
                                                curPos,
                                                (int)(offset - fileOffset) & 0xfffff,
                                                startPos + 13,
                                                20
                                            );
                                        }
                                    }
                                }
                            }
                        }
                        curPos += 16;
                        fileOffset++;
                    }
                }
                break;

            case VMStandardFilters.VMSF_DELTA:
                {
                    var dataSize = R[4] & unchecked((int)0xFFffFFff);
                    var channels = R[0] & unchecked((int)0xFFffFFff);
                    var srcPos = 0;
                    var border = (dataSize * 2) & unchecked((int)0xFFffFFff);
                    // Checks of unrar 5.x. If they fail, the data is left unfiltered: 0x20 stays 0.
                    if (
                        dataSize < 0
                        || dataSize >= VM_GLOBALMEMADDR / 2
                        || channels <= 0
                        || channels > MAX3_UNPACK_CHANNELS
                    )
                    {
                        break;
                    }
                    SetValue(false, mem, VM_GLOBALMEMADDR + 0x20, dataSize);

                    //		 bytes from same channels are grouped to continual data blocks,
                    //		 so we need to place them back to their interleaving positions

                    for (var curChannel = 0; curChannel < channels; curChannel++)
                    {
                        byte PrevByte = 0;
                        for (
                            var destPos = dataSize + curChannel;
                            destPos < border;
                            destPos += channels
                        )
                        {
                            mem[destPos] = (PrevByte = (byte)(PrevByte - mem[srcPos++]));
                        }
                    }
                }
                break;

            case VMStandardFilters.VMSF_RGB:
                {
                    // byte *SrcData=Mem,*DestData=SrcData+DataSize;
                    int dataSize = R[4],
                        width = R[0] - 3,
                        posR = R[1];
                    var channels = 3;
                    var srcPos = 0;
                    var destDataPos = dataSize;
                    // Checks of unrar 5.x. If they fail, the data is left unfiltered: 0x20 stays 0.
                    if (
                        dataSize < 3
                        || dataSize >= VM_GLOBALMEMADDR / 2
                        || width < 0
                        || width > dataSize
                        || posR < 0
                        || posR > 2
                    )
                    {
                        break;
                    }
                    SetValue(false, mem, VM_GLOBALMEMADDR + 0x20, dataSize);
                    for (var curChannel = 0; curChannel < channels; curChannel++)
                    {
                        long prevByte = 0;

                        for (var i = curChannel; i < dataSize; i += channels)
                        {
                            long predicted;
                            var upperPos = i - width;
                            if (upperPos >= 3)
                            {
                                var upperDataPos = destDataPos + upperPos;
                                var upperByte = mem[upperDataPos] & 0xff;
                                var upperLeftByte = mem[upperDataPos - 3] & 0xff;
                                predicted = prevByte + upperByte - upperLeftByte;
                                var pa = Math.Abs((int)(predicted - prevByte));
                                var pb = Math.Abs((int)(predicted - upperByte));
                                var pc = Math.Abs((int)(predicted - upperLeftByte));
                                if (pa <= pb && pa <= pc)
                                {
                                    predicted = prevByte;
                                }
                                else
                                {
                                    if (pb <= pc)
                                    {
                                        predicted = upperByte;
                                    }
                                    else
                                    {
                                        predicted = upperLeftByte;
                                    }
                                }
                            }
                            else
                            {
                                predicted = prevByte;
                            }

                            prevByte = ((predicted - mem[srcPos++]) & 0xff) & 0xff;
                            mem[destDataPos + i] = (byte)(prevByte & 0xff);
                        }
                    }
                    for (int i = posR, border = dataSize - 2; i < border; i += 3)
                    {
                        var G = mem[destDataPos + i + 1];
                        mem[destDataPos + i] = (byte)(mem[destDataPos + i] + G);
                        mem[destDataPos + i + 2] = (byte)(mem[destDataPos + i + 2] + G);
                    }
                }
                break;

            case VMStandardFilters.VMSF_AUDIO:
                {
                    int dataSize = R[4],
                        channels = R[0];
                    var srcPos = 0;
                    var destDataPos = dataSize;

                    //byte *SrcData=Mem,*DestData=SrcData+DataSize;
                    // Checks of unrar 5.x. If they fail, the data is left unfiltered: 0x20 stays 0.
                    if (
                        dataSize < 0
                        || dataSize >= VM_GLOBALMEMADDR / 2
                        || channels <= 0
                        || channels > 128
                    )
                    {
                        break;
                    }
                    SetValue(false, mem, VM_GLOBALMEMADDR + 0x20, dataSize);
                    for (var curChannel = 0; curChannel < channels; curChannel++)
                    {
                        long prevByte = 0;
                        long prevDelta = 0;
                        var Dif = new long[7];
                        int D1 = 0,
                            D2 = 0,
                            D3;
                        int K1 = 0,
                            K2 = 0,
                            K3 = 0;

                        for (
                            int i = curChannel, byteCount = 0;
                            i < dataSize;
                            i += channels, byteCount++
                        )
                        {
                            D3 = D2;
                            D2 = (int)(prevDelta - D1);
                            D1 = (int)prevDelta;

                            var predicted = (8 * prevByte) + (K1 * D1) + (K2 * D2) + (K3 * D3);
                            predicted = Utility.URShift(predicted, 3) & 0xff;

                            long curByte = mem[srcPos++];

                            predicted -= curByte;
                            mem[destDataPos + i] = (byte)predicted;
                            prevDelta = (byte)(predicted - prevByte);

                            //fix java byte
                            if (prevDelta >= 128)
                            {
                                prevDelta = 0 - (256 - prevDelta);
                            }
                            prevByte = predicted;

                            //fix java byte
                            if (curByte >= 128)
                            {
                                curByte = 0 - (256 - curByte);
                            }
                            var D = ((int)curByte) << 3;

                            Dif[0] += Math.Abs(D);
                            Dif[1] += Math.Abs(D - D1);
                            Dif[2] += Math.Abs(D + D1);
                            Dif[3] += Math.Abs(D - D2);
                            Dif[4] += Math.Abs(D + D2);
                            Dif[5] += Math.Abs(D - D3);
                            Dif[6] += Math.Abs(D + D3);

                            if ((byteCount & 0x1f) == 0)
                            {
                                long minDif = Dif[0],
                                    numMinDif = 0;
                                Dif[0] = 0;
                                for (var j = 1; j < Dif.Length; j++)
                                {
                                    if (Dif[j] < minDif)
                                    {
                                        minDif = Dif[j];
                                        numMinDif = j;
                                    }
                                    Dif[j] = 0;
                                }
                                switch ((int)numMinDif)
                                {
                                    case 1:
                                        if (K1 >= -16)
                                        {
                                            K1--;
                                        }
                                        break;

                                    case 2:
                                        if (K1 < 16)
                                        {
                                            K1++;
                                        }
                                        break;

                                    case 3:
                                        if (K2 >= -16)
                                        {
                                            K2--;
                                        }
                                        break;

                                    case 4:
                                        if (K2 < 16)
                                        {
                                            K2++;
                                        }
                                        break;

                                    case 5:
                                        if (K3 >= -16)
                                        {
                                            K3--;
                                        }
                                        break;

                                    case 6:
                                        if (K3 < 16)
                                        {
                                            K3++;
                                        }
                                        break;
                                }
                            }
                        }
                    }
                }
                break;

            case VMStandardFilters.VMSF_UPCASE:
                {
                    int dataSize = R[4],
                        srcPos = 0,
                        destPos = dataSize;
                    if (dataSize >= VM_GLOBALMEMADDR / 2)
                    {
                        break;
                    }
                    while (srcPos < dataSize)
                    {
                        var curByte = mem[srcPos++];
                        if (curByte == 2 && (curByte = mem[srcPos++]) != 2)
                        {
                            curByte = (byte)(curByte - 32);
                        }
                        mem[destPos++] = curByte;
                    }
                    SetValue(false, mem, VM_GLOBALMEMADDR + 0x1c, destPos - dataSize);
                    SetValue(false, mem, VM_GLOBALMEMADDR + 0x20, dataSize);
                }
                break;
        }
    }

    private void filterItanium_SetBits(int curPos, int bitField, int bitPos, int bitCount)
    {
        var inAddr = bitPos / 8;
        var inBit = bitPos & 7;
        var andMask = Utility.URShift(unchecked((int)0xffffffff), (32 - bitCount));
        andMask = ~(andMask << inBit);

        bitField <<= inBit;

        for (var i = 0; i < 4; i++)
        {
            Mem[curPos + inAddr + i] &= (byte)(andMask);
            Mem[curPos + inAddr + i] |= (byte)(bitField);
            andMask = (Utility.URShift(andMask, 8)) | unchecked((int)0xff000000);
            bitField = Utility.URShift(bitField, 8);
        }
    }

    private int filterItanium_GetBits(int curPos, int bitPos, int bitCount)
    {
        var inAddr = bitPos / 8;
        var inBit = bitPos & 7;
        var bitField = Mem[curPos + inAddr++] & 0xff;
        bitField |= (Mem[curPos + inAddr++] & 0xff) << 8;
        bitField |= (Mem[curPos + inAddr++] & 0xff) << 16;
        bitField |= (Mem[curPos + inAddr] & 0xff) << 24;
        bitField = Utility.URShift(bitField, inBit);
        return (bitField & (Utility.URShift(unchecked((int)0xffffffff), (32 - bitCount))));
    }

    public void setMemory(int pos, byte[] data, int offset, int dataSize)
    {
        if (pos < VM_MEMSIZE)
        {
            // Use Array.Copy for fast bulk memory operations instead of byte-by-byte loop
            // Calculate how much data can actually fit in VM memory
            int copyLength = Math.Min(dataSize, VM_MEMSIZE - pos);
            copyLength = Math.Min(copyLength, data.Length - offset);

            if (copyLength > 0)
            {
                Array.Copy(data, offset, Mem, pos, copyLength);
            }
        }
    }
}

//
