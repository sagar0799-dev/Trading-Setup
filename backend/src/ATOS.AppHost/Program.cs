var builder = DistributedApplication.CreateBuilder(args);

var aiServices = builder.AddExecutable(
        "atos-ai-services",
        "python",
        Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../../../ai-services")),
        "-m", "uvicorn", "app.main:app", "--host", "0.0.0.0", "--port", "8001")
    .WithHttpEndpoint(port: 8001, name: "http", isProxied: false);

var api = builder.AddProject<Projects.ATOS_Api>("atos-api")
    .WithEnvironment("AI_SERVICE_URL", "http://localhost:8001")
    .WithEnvironment("ASPNETCORE_URLS", "http://localhost:5000")
    .WaitFor(aiServices);

var npmCmd = OperatingSystem.IsWindows() ? "npm.cmd" : "npm";
builder.AddExecutable(
        "atos-frontend",
        npmCmd,
        Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../../../frontend")),
        "run", "dev", "--", "--port", "5173")
    .WithHttpEndpoint(port: 5173, name: "http", isProxied: false)
    .WithEnvironment("VITE_API_URL", "http://localhost:5000")
    .WaitFor(api);

builder.Build().Run();
