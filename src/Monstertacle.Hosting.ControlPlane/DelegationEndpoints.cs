using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.Security;
using Access = Monstertacle.Hosting.Security.BrokerPolicy.Access;

namespace Monstertacle.Hosting.ControlPlane;

internal static class DelegationEndpoints
{
    internal static void Map(RouteGroupBuilder sessions, BrokerPolicy policy)
    {
        var route = sessions.MapGroup("/{sessionId:guid}/jobs/{jobId:guid}/delegation");
        route.MapGet("", (Guid sessionId, Guid jobId, HttpContext context, SessionStore store) =>
            store.Delegation(policy, Caller(context), sessionId, jobId) is { } state ? Results.Ok(state) : Results.NotFound());
        route.MapPost("", (Guid sessionId, Guid jobId, DelegateJob request, HttpContext context, SessionStore store) =>
            Respond(store.Delegate(policy, Caller(context), sessionId, jobId, request)));
        route.MapPost("/continuation", (Guid sessionId, Guid jobId, RegisterParentContinuation request, HttpContext context, SessionStore store) =>
            Respond(store.RegisterContinuation(policy, Caller(context), sessionId, jobId, request)));
        route.MapPost("/accept", (Guid sessionId, Guid jobId, AcceptDelegatedJob request, HttpContext context, SessionStore store) =>
            Respond(store.AcceptDelegation(policy, Caller(context), sessionId, jobId, request)));
    }

    private static Access Caller(HttpContext context) => (Access)context.Items[typeof(Access)]!;

    private static IResult Respond(SessionStore.Disposition result) => result.Outcome switch
    {
        SessionStore.DispositionOutcome.Ok => Results.Ok(result.State),
        SessionStore.DispositionOutcome.Conflict => Results.Conflict(),
        SessionStore.DispositionOutcome.Invalid => Results.BadRequest(),
        SessionStore.DispositionOutcome.Capacity => Results.StatusCode(StatusCodes.Status429TooManyRequests),
        _ => Results.NotFound()
    };
}
