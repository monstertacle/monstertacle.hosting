namespace Monstertacle.Hosting.Tests;

internal sealed class BrokerFixture : IAsyncDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory();

    public BrokerFixture()
    {
        Policy = new(directory.FullName);
        State = new(directory.FullName);
        Broker = new(directory.FullName, Policy, State, Certificates, Issuer);
        Mcp = new(directory.FullName, Policy, Broker, Certificates, Issuer);
        Workload = new(Certificates, Issuer, Policy);
    }

    public FixtureCertificates Certificates { get; } = new();
    public FixtureIssuer Issuer { get; } = new();
    public FixturePolicy Policy { get; }
    public FixtureState State { get; }
    public BrokerHostFixture Broker { get; }
    public McpHostFixture Mcp { get; }
    public WorkloadExchangeFixture Workload { get; }

    public async ValueTask DisposeAsync()
    {
        await Broker.StopAsync();
        Issuer.Dispose();
        Certificates.Dispose();
        directory.Delete(recursive: true);
    }
}
