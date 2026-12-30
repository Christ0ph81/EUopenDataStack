# EUopenDataStack

## Aim
EUopenDataStack is a free, open-source, scalable data stack designed to run on local, affordable hardware. It does not require cloud infrastructure or a GPU.

## Current state
The Aspire AppHost currently orchestrates:

- **Redis** for output caching in `app.Web`.
- **`app.ApiService`** for the backend API, including health checks, DuckDB client registration, and the Ollama chat endpoint.
- **`app.Web`** for the web frontend.
- **`analytics`** for an embedded DuckDB database using the Aspire Community Toolkit.
- **`ollama`** for CPU-based local model hosting, persistent model storage, and Open WebUI.
- **`ollama-ministral`** for `ministral-3:3b`, referenced by `app.ApiService`.

DuckDB runs inside the API process; it does not require a separate database server or container. The AppHost points `analytics` at `data/euopendatastack.duckdb`, and the API opens that file with `AccessMode=ReadOnly` for chat queries. Use `scripts/seed_duckdb.cs` to create or reseed the file while the AppHost is stopped.

Ollama downloads `ministral-3:3b` on the first container start and stores it in a persistent Docker volume. The API receives the model connection environment variables through `WithReference(ministral)` and registers an OllamaSharp `IChatClient` for the `ollama-ministral` model resource. The API intentionally does not wait for the model download, so start the AppHost and keep it running until the model resource becomes healthy before chatting.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Aspire CLI](https://aspire.dev/)
- [Docker](https://docs.docker.com/get-docker/) or Podman for container resources such as Redis
- [VS Code](https://code.visualstudio.com/) with the Aspire and C# extensions for F5 debugging
- [Ollama](https://ollama.com/download) for optional manual model use outside Aspire

## Build and run

Run these commands from the repository root:

```bash
./scripts/dotnet-with-system-libs.sh dotnet build src/app/app.sln
./scripts/dotnet-with-system-libs.sh aspire start --apphost src/app/app.AppHost/app.AppHost.csproj --no-build
```

Open the Aspire dashboard URL printed in the terminal. See [Troubleshooting native library loading](#troubleshooting-native-library-loading) for why the wrapper is used.

## Chat

The web frontend exposes an interactive chat page at `/chat` in the left navigation. It calls the API through service discovery as `https+http://apiservice`.

`app.ApiService` registers the model resource with:

```csharp
builder.AddOllamaApiClient("ollama-ministral").AddChatClient();
```

It exposes `POST /api/chat` with this JSON shape:

```json
{
  "message": "What is 2+2?",
  "history": [
    { "role": "user", "content": "Reply with exactly: CHAT_OK" },
    { "role": "assistant", "content": "CHAT_OK" }
  ]
}
```

`history` is optional. The response is:

```json
{
  "reply": "4"
}
```

Example request against a running AppHost:

```bash
curl -X POST http://localhost:5417/api/chat \
  -H 'Content-Type: application/json' \
  -d '{"message":"Reply with exactly: CHAT_OK"}'
```

The port is assigned dynamically; use the `apiservice` endpoint shown by `aspire describe apiservice` or the Aspire dashboard.

In development, `GET /health` on the API returns the combined health checks (`self`, DuckDB, and Ollama). The Aspire dashboard also shows the same health state per resource. HTTP clients created by `AddServiceDefaults` use a 5-minute per-attempt and total request timeout.

### DuckDB-backed chat

The chat page has an **Answer with DuckDB and show SQL** option. When enabled, the web frontend calls `POST /api/ask` instead of `/api/chat`. To avoid HTTP timeouts, `POST /api/ask` immediately returns `202 Accepted` with a job id, and the frontend polls `GET /api/ask/{id}` while the request is processed. The API reads the DuckDB schema and sample rows, asks `ministral-3:3b` for SQL, validates that only a single read-only `SELECT`/`WITH` query is returned, executes it against `analytics`, and the completed job contains:

```json
{
  "answer": "There are 2 rows in sample and 2 rows in demo.",
  "sql": "SELECT category, COUNT(*) AS row_count FROM seed_items GROUP BY category ORDER BY category LIMIT 1000",
  "columns": ["category", "row_count"],
  "rows": [
    { "category": "demo", "row_count": 2 },
    { "category": "sample", "row_count": 2 }
  ]
}
```

The AppHost points the `analytics` DuckDB resource at `data/euopendatastack.duckdb`; the API opens it with `AccessMode=ReadOnly` and only executes validated `SELECT`/`WITH` queries. Reseed that file with `scripts/seed_duckdb.cs` while the AppHost is stopped.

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

The AppHost now hosts Ollama and automatically downloads `ministral-3:3b` on the first container start. Keep the AppHost running until the model resource becomes healthy; the dashboard shows download progress. The persistent volume keeps the model across container restarts, and Open WebUI is available from the dashboard for browser-based administration.

Manual Ollama installation is only needed for model use outside Aspire:

```bash
curl -fsSL https://ollama.com/install.sh | sh
ollama --version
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

## Local DuckDB data folder

The repository root contains a `data/` folder for local DuckDB files. `data/euopendatastack.duckdb` is a seeded example database.

Create or reseed a DuckDB file from the repository root with:

```bash
./scripts/dotnet-with-system-libs.sh dotnet run scripts/seed_duckdb.cs
```

The script defaults to `data/euopendatastack.duckdb`, creates the folder/file if needed, and seeds a `seed_items` table with four dummy rows. Pass a different path to create another database, for example:

```bash
./scripts/dotnet-with-system-libs.sh dotnet run scripts/seed_duckdb.cs -- data/another.duckdb --fresh
```

`--fresh` deletes an existing file before recreating it.

## Troubleshooting native library loading

On systems where `LD_LIBRARY_PATH` points to incompatible native libraries, .NET may abort because it cannot load ICU. Depending on where the failure occurs, this can surface as `Couldn't find a valid ICU package` or as an MSBuild child-node error such as `MSB4166`.

Use the repository wrapper for .NET, Aspire, and VS Code commands:

```bash
./scripts/dotnet-with-system-libs.sh <command> [arguments...]
```

The wrapper clears `LD_LIBRARY_PATH` and `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT` before executing the command. This allows the system ICU and C++ libraries to load while preserving normal globalization behavior.
