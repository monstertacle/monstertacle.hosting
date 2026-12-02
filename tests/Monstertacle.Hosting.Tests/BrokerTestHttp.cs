using System.Net;
using System.Net.Http.Json;
using Monstertacle.Hosting.Contracts;

namespace Monstertacle.Hosting.Tests;

internal static class BrokerTestHttp
{
    public static async Task<JobClaim> Claim(HttpClient client, ClaimJob mutation)
    {
        using var response = await client.PostAsJsonAsync(WorkerContract.Route + "/claims", mutation);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return Assert.IsType<JobClaim>(await response.Content.ReadFromJsonAsync<JobClaim>());
    }

    public static string WorkerJobPath(JobClaim claim) =>
        $"{WorkerContract.Route}/jobs/{claim.JobId}/claims/{claim.Fence}";
    public static async Task<SessionStatus> ReadStatus(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return Assert.IsType<SessionStatus>(await response.Content.ReadFromJsonAsync<SessionStatus>());
    }
}
