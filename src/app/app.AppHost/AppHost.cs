var builder = DistributedApplication.CreateBuilder(args);

var cache = builder.AddRedis("cache");
var dataDirectory = Path.GetFullPath(Path.Combine(
    builder.Environment.ContentRootPath, "..", "..", "..", "data"));
var analytics = builder.AddDuckDB("analytics", dataDirectory, "euopendatastack.duckdb");
var ollama = builder.AddOllama("ollama")
    .WithDataVolume()
    .WithOpenWebUI();
var ministral = ollama.AddModel("ollama-ministral", "ministral-3:3b");

var apiService = builder.AddDotnetProject("apiservice", "../app.ApiService/app.ApiService.csproj")
    .WithReference(analytics)
    .WithReference(ministral)
    .WithHttpHealthCheck("/health");

builder.AddDotnetProject("webfrontend", "../app.Web/app.Web.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(cache)
    .WaitFor(cache)
    .WithReference(apiService)
    .WaitFor(apiService);

builder.Build().Run();
