using Microsoft.Extensions.DependencyInjection;
using WellSiteAutoPilot.IntegrationGateway;
using WellSiteAutoPilot.TestAdapterGateway;

// The shipped Gateway with one more adapter, added the way any host adds a provider: a registration in its services.
// CI runs this in place of the Gateway so authoring, packaging and execution are proved against a provider that shares
// nothing with ForeSite, CygNet or the simulator.
var builder = GatewayHost.CreateBuilder(args);
builder.Services.AddSingleton(TestBenchAdapter.Registration());
GatewayHost.Build(builder).Run();
