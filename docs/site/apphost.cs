#:sdk Aspire.AppHost.Sdk@17.0.0
#:property ManagePackageVersionsCentrally=false
#:package Aspire.Hosting.JavaScript@17.0.0

var builder = DistributedApplication.CreateBuilder(args);
builder.AddJavaScriptApp("manual", ".")
    .WithNpm(install: false)
    .WithHttpEndpoint(env: "PORT")
    .WithHttpHealthCheck("/");
await builder.Build().RunAsync();
