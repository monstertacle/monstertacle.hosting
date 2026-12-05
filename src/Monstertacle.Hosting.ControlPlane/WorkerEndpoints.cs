using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.Security;
using Worker = Monstertacle.Hosting.ControlPlane.WorkerRegistrations.WorkerIdentity;

namespace Monstertacle.Hosting.ControlPlane;

internal static class WorkerEndpoints
{
    internal static void Map(WebApplication app, BrokerPolicy policy)
    {
        var workers = app.MapGroup(WorkerContract.Route)
            .AddEndpointFilter((invocation, next) => invocation.HttpContext.Features.Get<Worker>() is null
                ? ValueTask.FromResult<object?>(Results.StatusCode(StatusCodes.Status403Forbidden))
                : next(invocation));
        workers.MapPost("/claims", (ClaimJob request, HttpContext context, SessionStore store) =>
        {
            if (request.MutationId == Guid.Empty)
            {
                return Results.BadRequest();
            }

            var claim = store.Claim(CurrentWorker(context), request.MutationId, policy, SupportsContinuation(context));
            return claim is null ? Results.NoContent() : Results.Ok(claim);
        });
        workers.MapGet("/jobs/{jobId:guid}/claims/{fence:guid}", (Guid jobId, Guid fence, HttpContext context,
            SessionStore store) => store.Observe(CurrentWorker(context), jobId, fence) is { } claim
                ? Results.Ok(claim)
                : Results.NotFound());
        workers.MapPost("/jobs/{jobId:guid}/claims/{fence:guid}/dispatch", (Guid jobId, Guid fence,
            HttpContext context, SessionStore store) => store.AuthorizeDispatch(CurrentWorker(context), jobId, fence, policy, SupportsContinuation(context)) switch
            {
                { Outcome: SessionStore.DispatchOutcome.Authorized, Dispatch: var dispatch } => Results.Ok(dispatch),
                { Outcome: SessionStore.DispatchOutcome.Denied } => Results.StatusCode(StatusCodes.Status403Forbidden),
                { Outcome: SessionStore.DispatchOutcome.Unavailable } => Results.Conflict(),
                _ => Results.NotFound()
            });
        workers.MapPost("/jobs/{jobId:guid}/claims/{fence:guid}/observation", (Guid jobId, Guid fence,
            JobObservation observation, HttpContext context, SessionStore store) =>
            {
                if (!observation.IsValid())
                {
                    return Results.BadRequest();
                }

                return store.RecordObservation(CurrentWorker(context), jobId, fence, observation) switch
                {
                    SessionStore.ObservationOutcome.Accepted => Results.NoContent(),
                    SessionStore.ObservationOutcome.Conflict => Results.Conflict(),
                    _ => Results.NotFound()
                };
            });

        workers.MapPost("/jobs/{jobId:guid}/claims/{fence:guid}/result", (Guid jobId, Guid fence,
            JobCompletion completion, HttpContext context, SessionStore store) =>
            store.Complete(CurrentWorker(context), jobId, fence, completion) switch
            {
                { Outcome: SessionStore.ResultOutcome.Accepted, Result: var result } => Results.Ok(result),
                { Outcome: SessionStore.ResultOutcome.Invalid } => Results.BadRequest(),
                { Outcome: SessionStore.ResultOutcome.Conflict } => Results.Conflict(),
                _ => Results.NotFound()
            });
    }

    private static bool SupportsContinuation(HttpContext context) => context.Request.Headers[WorkerContract.ContinuationHeader] == "1";

    private static Worker CurrentWorker(HttpContext context) => context.Features.Get<Worker>()!;
}
