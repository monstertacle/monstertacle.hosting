using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.ControlPlane;
using Monstertacle.Hosting.Security;
using System.Net.Http.Json;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;

namespace Monstertacle.Hosting.Tests;

public sealed class DelegationGrantFenceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EarlierHttpGrantCannotAuthorizeMutationAfterWriterWait(bool acceptance)
    {
        await using var test = new DelegationFixture();
        await test.StartAsync();
        var request = await test.Request();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Broker:DatabaseFile"] = test.Host.State.DatabasePath, ["Broker:PolicyFile"] = test.Host.Policy.FilePath
        }).Build();
        var policy = new BrokerPolicy(config.GetSection("Broker"), null);
        var caller = policy.Resolve(new BrokerPolicy.Identity(Issuer, "first"))!;
        var store = new SessionStore(config, TimeProvider.System);
        var parent = test.Parent;
        var decide = () => store.Delegate(policy, caller, parent.SessionId, parent.JobId, request);
        if (acceptance)
        {
            await test.Admit(request);
            var child = await test.Complete("secondary", "succeeded", "completed evidence");
            var result = await test.Owner.GetFromJsonAsync<VerifiedSessionResult>($"{Sessions}/{child.SessionId}/result");
            var decision = new AcceptDelegatedJob(Guid.NewGuid(), 1, child.SessionId, result!.Sha256);
            decide = () => store.AcceptDelegation(policy, caller, parent.SessionId, parent.JobId, decision);
        }
        using var holder = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = test.Host.State.DatabasePath, Pooling = false }.ToString());
        holder.Open();
        using var writer = holder.BeginTransaction(deferred: false);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = Task.Run(() => { ready.SetResult(); return decide(); });
        await ready.Task;
        await Task.Delay(150);
        Assert.False(blocked.IsCompleted);
        test.SetPolicy(pair: false);
        writer.Commit();
        Assert.Equal(SessionStore.DispositionOutcome.Missing, (await blocked).Outcome);
        test.SetPolicy();
        var state = await test.Owner.GetFromJsonAsync<JobDelegation>(test.Route);
        Assert.Equal(acceptance ? 1 : 0, state!.Revision);
    }
}
