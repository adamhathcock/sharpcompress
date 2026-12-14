#if LEGACY_DOTNET
using System;
using System.Threading.Tasks;

namespace System.Runtime.CompilerServices;

// The legacy attribute only permits type declarations. The C# compiler recognizes
// this name for method-level overrides when the attribute also permits methods.
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
internal sealed class AsyncMethodBuilderAttribute(Type builderType) : Attribute
{
    public Type BuilderType { get; } = builderType;
}

// .NET 6+ supplies the pooling builders. On older targets use the ordinary
// ValueTask builders so the same annotations preserve the original behavior.
internal struct PoolingAsyncValueTaskMethodBuilder
{
    private AsyncValueTaskMethodBuilder builder;

    public static PoolingAsyncValueTaskMethodBuilder Create() =>
        new() { builder = AsyncValueTaskMethodBuilder.Create() };

    public ValueTask Task => builder.Task;

    public void Start<TStateMachine>(ref TStateMachine stateMachine)
        where TStateMachine : IAsyncStateMachine => builder.Start(ref stateMachine);

    public void SetStateMachine(IAsyncStateMachine stateMachine) =>
        builder.SetStateMachine(stateMachine);

    public void SetResult() => builder.SetResult();

    public void SetException(Exception exception) => builder.SetException(exception);

    public void AwaitOnCompleted<TAwaiter, TStateMachine>(
        ref TAwaiter awaiter,
        ref TStateMachine stateMachine
    )
        where TAwaiter : INotifyCompletion
        where TStateMachine : IAsyncStateMachine =>
        builder.AwaitOnCompleted(ref awaiter, ref stateMachine);

    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(
        ref TAwaiter awaiter,
        ref TStateMachine stateMachine
    )
        where TAwaiter : ICriticalNotifyCompletion
        where TStateMachine : IAsyncStateMachine =>
        builder.AwaitUnsafeOnCompleted(ref awaiter, ref stateMachine);
}

internal struct PoolingAsyncValueTaskMethodBuilder<TResult>
{
    private AsyncValueTaskMethodBuilder<TResult> builder;

    public static PoolingAsyncValueTaskMethodBuilder<TResult> Create() =>
        new() { builder = AsyncValueTaskMethodBuilder<TResult>.Create() };

    public ValueTask<TResult> Task => builder.Task;

    public void Start<TStateMachine>(ref TStateMachine stateMachine)
        where TStateMachine : IAsyncStateMachine => builder.Start(ref stateMachine);

    public void SetStateMachine(IAsyncStateMachine stateMachine) =>
        builder.SetStateMachine(stateMachine);

    public void SetResult(TResult result) => builder.SetResult(result);

    public void SetException(Exception exception) => builder.SetException(exception);

    public void AwaitOnCompleted<TAwaiter, TStateMachine>(
        ref TAwaiter awaiter,
        ref TStateMachine stateMachine
    )
        where TAwaiter : INotifyCompletion
        where TStateMachine : IAsyncStateMachine =>
        builder.AwaitOnCompleted(ref awaiter, ref stateMachine);

    public void AwaitUnsafeOnCompleted<TAwaiter, TStateMachine>(
        ref TAwaiter awaiter,
        ref TStateMachine stateMachine
    )
        where TAwaiter : ICriticalNotifyCompletion
        where TStateMachine : IAsyncStateMachine =>
        builder.AwaitUnsafeOnCompleted(ref awaiter, ref stateMachine);
}
#endif
