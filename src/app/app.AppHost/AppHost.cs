var builder = DistributedApplication.CreateBuilder(args);

var cache = builder.AddRedis("cache");
var analytics = builder.AddDuckDB("analytics");

var apiService = builder.AddDotnetProject("apiservice", "../app.ApiService/app.ApiService.csproj")
    .WithReference(analytics)
    .WithHttpHealthCheck("/health");

builder.AddDotnetProject("webfrontend", "../app.Web/app.Web.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health")
    .WithReference(cache)
    .WaitFor(cache)
    .WithReference(apiService)
    .WaitFor(apiService);

builder.Build().Run();
