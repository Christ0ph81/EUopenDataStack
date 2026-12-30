# EUopenDataStack

## Aim
EUopenDataStack is a free, open-source, scalable data stack designed to run on local, affordable hardware. It does not require cloud infrastructure or a GPU.

## Current state
The Aspire AppHost currently orchestrates:

- **Redis** for output caching in `app.Web`.
- **`app.ApiService`** for the backend API, including health checks and DuckDB client registration.
- **`app.Web`** for the web frontend.
- **`analytics`** for an embedded DuckDB database using the Aspire Community Toolkit.

DuckDB runs inside the API process; it does not require a separate database server or container. The current AppHost configuration uses the toolkit default of a new random temporary `.duckdb` file on each run, so application data is not reused between runs.

The planned natural-language interface will use a local model through Ollama. Ollama is not yet connected to the application.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Aspire CLI](https://aspire.dev/)
- [Docker](https://docs.docker.com/get-docker/) or Podman for container resources such as Redis
- [VS Code](https://code.visualstudio.com/) with the Aspire and C# extensions for F5 debugging
- [Ollama](https://ollama.com/download) for local model experiments

## Build and run

Run these commands from the repository root:

```bash
./scripts/dotnet-with-system-libs.sh dotnet build src/app/app.sln
./scripts/dotnet-with-system-libs.sh aspire start --apphost src/app/app.AppHost/app.AppHost.csproj --no-build
```

Open the Aspire dashboard URL printed in the terminal. See [Troubleshooting native library loading](#troubleshooting-native-library-loading) for why the wrapper is used.

## Debug with VS Code

Select **Aspire: Launch default AppHost** in the Run and Debug view and press **F5**. The profile in `.vscode/launch.json` starts the AppHost, applies the required native-library environment, and uses the configured Firefox dashboard behavior.

The launch profile contains environment settings equivalent to the shell wrapper; it does not execute the script. Its library paths are specific to Ubuntu x64 and should be adjusted for other platforms.

## Tests

Run the DuckDB seed test with:

```bash
./scripts/dotnet-with-system-libs.sh dotnet test src/app/app.ApiService.Tests/app.ApiService.Tests.csproj
```

The test creates a temporary `dummy.duckdb`, creates and seeds a table, reopens the file to verify the rows, and removes the temporary directory afterward.

### .NET Core Test Explorer

`.vscode/settings.json` configures [.NET Core Test Explorer](https://marketplace.visualstudio.com/items?itemName=formulahendry.dotnet-test-explorer) to discover `**/*Tests.csproj` and expand the test tree automatically.

If VS Code inherits an incompatible native-library path, start it through the wrapper so test discovery also uses the system libraries:

```bash
./scripts/dotnet-with-system-libs.sh code .
```

Then open **Test Explorer** and refresh the tests.

## Local LLM setup

This prepares the local model for the planned natural-language interface; it is not yet an application integration.

Install Ollama and verify the installation:

```bash
curl -fsSL https://ollama.com/install.sh | sh
ollama --version
```

Pull and run the current model choice:

```bash
ollama pull ministral-3:3b
ollama run ministral-3:3b
```

Available small-model options include:

- [Ministral 3 3B](https://ollama.com/library/ministral-3:3b), the current choice.
- [TinyLlama](https://ollama.com/library/tinyllama), for a smaller memory footprint.

## DuckDB references

- [DuckDB documentation](https://duckdb.org/docs/current/)
- [Aspire Community Toolkit DuckDB client](https://github.com/CommunityToolkit/Aspire/blob/main/src/CommunityToolkit.Aspire.DuckDB.NET.Data/README.md)
- [DuckDB.NET](https://github.com/Giorgi/DuckDB.NET)

The AppHost declares the database with `builder.AddDuckDB("analytics")`, and the API registers the matching connection with `builder.AddDuckDBConnection("analytics")`.

## Troubleshooting native library loading

On systems where `LD_LIBRARY_PATH` points to incompatible native libraries, .NET may abort because it cannot load ICU. Depending on where the failure occurs, this can surface as `Couldn't find a valid ICU package` or as an MSBuild child-node error such as `MSB4166`.

Use the repository wrapper for .NET, Aspire, and VS Code commands:

```bash
./scripts/dotnet-with-system-libs.sh <command> [arguments...]
```

The wrapper clears `LD_LIBRARY_PATH` and `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT` before executing the command. This allows the system ICU and C++ libraries to load while preserving normal globalization behavior.
