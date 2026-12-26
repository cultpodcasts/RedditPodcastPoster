using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Hosting;
using Azure;
using Indexer;

var host = HostFactory.Create(
    args,
    Ioc.ConfigureServices,
    worker => worker.UseMiddleware<AuditActorMiddleware>());
host.Run();