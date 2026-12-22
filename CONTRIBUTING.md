# Contributing to OpenKern

For a bug report, include the OpenKern commit, the workspace or example you started with, the steps you took, and the behavior you expected. For a feature request, describe what someone needs to do in the issue tracker or inventory example. Report suspected security issues privately using the [security policy](SECURITY.md).

If you are building an application, start with the [product catalog](examples/README.md) and [configuration guide](docs/configuration.md). The [local demo](README.md#quick-start) needs no credentials from your own installation.

## Make a change

1. Install a .NET 10 SDK in the 10.0.4xx feature band (10.0.405 or later) and start a Docker-compatible daemon. From the repository root, run `dotnet restore OpenKern.slnx`.
2. Find the [behavior scenario](docs/specs/README.md) closest to your change. The [component map](docs/architecture.md#internal-structure) identifies which component owns a write and which contracts callers can use.
3. Run the affected tests first. For example, `dotnet test OpenKern.Tests --filter FullyQualifiedName~WorkspaceSchemaTests` checks the shipped examples against the schema. For backend changes, also run `dotnet test OpenKern.Tests --filter FullyQualifiedName~ArchitectureTests`. Then run `dotnet test OpenKern.slnx -c Release`. The integration tests create their own PostgreSQL containers.
4. If you change a dependency, run `python3 scripts/verify-package-licenses.py` after restoring and update the notices for dependencies shipped in the host or browser client.
5. In your pull request, describe the user-visible change, link the relevant scenario or issue, and list the tests or walkthrough you ran. For a UI change, a screenshot using the local demo data helps reviewers reproduce the result.

## Work in Rider

Open `OpenKern.slnx` and let Rider restore the packages. Right-click `OpenKern.Tests` and choose **Run Unit Tests**. The shared **OpenKern Board · Demo** profile launches the [browser walkthrough](docs/browser-walkthrough.md). For the standalone host, run the **http** profile from [launchSettings.json](OpenKern/Properties/launchSettings.json). The [HTTP request file](OpenKern/OpenKern.http) targets that profile.

## AI-assisted development

OpenKern uses AI coding agents to help implement changes and write regression tests. Give an agent the [kernel instructions](AGENTS.md) or the [application authoring instructions](examples/AGENTS.md), the user scenario and a way to verify the result.

For example, the kernel guide keeps database calls out of Business. A review found that workflow check reads crossed this boundary. The [check store](OpenKern/Components/WorkflowAndDelivery/CheckDelivery/DataAccess/CheckStore.cs) now supplies the data used by the [check reader](OpenKern/Components/WorkflowAndDelivery/CheckDelivery/Business/CheckReader.cs). The [architecture test](OpenKern.Tests/ArchitectureTests.cs) inspects compiled Business code for direct database dependencies. Reviewers still need to check which component owns a write and which permissions apply.
