using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Monstertacle.Hosting.Contracts;
using static Monstertacle.Hosting.Tests.BrokerTestHttp;

namespace Monstertacle.Hosting.Tests;

internal static class WorkerResultHttp
{
    public static ArtifactUpload Output(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        return new("output", bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes);
    }

    public static async Task PublishAsync(HttpClient worker, Guid sessionId, JobClaim claim, string state,
        ArtifactUpload[] artifacts, CancellationToken cancellationToken)
    {
        using var response = await worker.PostAsJsonAsync($"{WorkerJobPath(claim)}/result",
            new JobCompletion(ResultContract.Version, sessionId, claim.JobId, new(state, "confirmed-ended"), artifacts),
            cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public static async Task AssertCompletionReplayAsync(HttpClient worker, HttpClient otherLane, Guid sessionId, Guid jobId,
        Guid fence, CancellationToken ct)
    {
        var evidence = new JobObservation("succeeded", "confirmed-ended");
        var upload = Output("fixture output");
        var completion = new JobCompletion(ResultContract.Version, sessionId, jobId, evidence, [upload]);
        var resultUrl = $"{WorkerContract.Route}/jobs/{jobId}/claims/{fence}/result";
        using var replay = await worker.PostAsJsonAsync(resultUrl, completion, ct);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var verified = await replay.Content.ReadFromJsonAsync<VerifiedJobResult>(ct);
        Assert.Equal(upload.Sha256, Assert.Single(verified!.Manifest.Artifacts).Sha256);
        Assert.Equal(64, verified.Sha256.Length);

        using var tampered = await worker.PostAsJsonAsync(resultUrl,
            completion with { Artifacts = [upload with { Sha256 = new string('0', 64) }] }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);
        using var changed = await worker.PostAsJsonAsync(resultUrl,
            completion with { Artifacts = [Output("different output")] }, ct);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        using var wrongLane = await otherLane.PostAsJsonAsync(resultUrl, completion, ct);
        Assert.Equal(HttpStatusCode.NotFound, wrongLane.StatusCode);
    }
}
