# Contributing to SharpCompress

## Choose the right branch

Create your branch from the branch listed below and select it as the **base** of your pull request on GitHub.

| What are you contributing? | Base branch |
| --- | --- |
| A patch for an already released version | `release` |
| A change for a new version, including a new feature or a fix intended for that version | `master` |

If you're unsure which version should receive a fix, mention the affected version in a GitHub issue and ask before starting work.

## Before you start

Search existing issues and pull requests for related work. For changes that affect multiple archive formats or shared streams, describe the proposed behavior and how you'll test it in an issue first. The [roadmap](docs/roadmap.md) lists open questions and existing tests.

## Build and test

Install the .NET SDK specified in `global.json` on your chosen branch. From the repository root, run:

```sh
dotnet tool restore
dotnet build src/SharpCompress/SharpCompress.csproj --framework net10.0
dotnet test --project tests/SharpCompress.Test/SharpCompress.Test.csproj --framework net10.0
```

Add a regression test for a bug fix or tests that demonstrate new behavior. Cover both synchronous and asynchronous APIs when the change affects both. Update the relevant [documentation](docs/) for changes to public APIs or supported formats.

Format your changes and verify the result before submitting:

```sh
dotnet csharpier format .
dotnet csharpier check .
```

## Open a pull request

- Double-check the base branch. For a patch, name the released version it fixes.
- Explain the problem, what changed, and how you tested it. Link any related issues.
- Keep the diff focused and leave out unrelated formatting changes.
