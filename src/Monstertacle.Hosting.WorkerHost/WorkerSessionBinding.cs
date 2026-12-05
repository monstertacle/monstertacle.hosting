using System.Security.Cryptography;
using System.Text;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Multisession;
using Monstertacle.Multisession.Contracts;
using Monstertacle.Multisession.Requests;

namespace Monstertacle.Hosting.WorkerHost;

internal static class WorkerSessionBinding
{
    internal static SubmitRequest Submission(JobClaim claim, string task) =>
        new(claim.Parent?.JobId ?? claim.JobId, task, TimeSpan.FromMinutes(2), null, false);

    internal static async Task<bool> PrepareAsync(SessionRuntime runtime, JobClaim claim, string profile, CancellationToken token)
    {
        if (claim.Parent is { } parent)
        {
            var original = await OriginalAsync(runtime, parent, profile, true, token);
            if (original is null) return false;
            string? cursor = null;
            do
            {
                var page = await runtime.Requests.ListRequestsAsync(parent.JobId, 16, cursor, token);
                if (page.Items.Any(item => item.Sequence > original.Sequence)) return false;
                cursor = page.NextCursor;
            } while (cursor is not null);
            return true;
        }

        var session = await runtime.Sessions.GetSessionAsync(claim.JobId, token);
        if (session is null)
            await runtime.Sessions.CreateSessionAsync(claim.JobId, profile, new(null, null), token);
        else if (session.AgentProfileId != profile)
            throw new InvalidOperationException("The existing runtime session uses a different worker profile.");
        return true;
    }

    internal static async Task<bool> MatchesExistingAsync(SessionRuntime runtime, JobClaim claim, RequestSnapshot existing,
        string profile, CancellationToken token)
    {
        if (claim.Parent is not { } parent) return true;
        var original = await OriginalAsync(runtime, parent, profile, false, token);
        return original is not null && existing.Sequence == original.Sequence + 1 &&
            existing.SubmissionFingerprint == RequestSubmissionFingerprint.Compute(Submission(claim, parent.Acknowledgement));
    }

    private static async Task<RequestSnapshot?> OriginalAsync(SessionRuntime runtime, ParentBinding parent, string profile, bool requireOpen,
        CancellationToken token)
    {
        var original = await runtime.Requests.GetRequestAsync(parent.Fence, token);
        if (original is not { State: RequestState.Succeeded, Certainty: ExecutionCertainty.ConfirmedEnded, Result.OutputComplete: true } ||
            original.SessionId != parent.JobId || Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(original.Result.Output))) != parent.ParentOutputSha256)
            return null;
        var retained = await runtime.Sessions.GetSessionAsync(parent.JobId, token);
        if (retained?.AgentProfileId != profile) return null;
        return !requireOpen || retained is { Lifecycle: SessionLifecycle.Open, BlockReason: SessionBlockReason.None } ? original : null;
    }
}
