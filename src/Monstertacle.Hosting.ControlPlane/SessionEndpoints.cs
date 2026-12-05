using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.Security;
using Access = Monstertacle.Hosting.Security.BrokerPolicy.Access;

namespace Monstertacle.Hosting.ControlPlane;

internal static class SessionEndpoints
{
    internal static void Map(WebApplication app, BrokerPolicy policy)
    {
        var sessions = app.MapGroup(SessionContract.Route)
            .RequireAuthorization()
            .AddEndpointFilter(async (invocation, next) =>
            {
                var context = invocation.HttpContext;
                if (policy.Resolve(context.User) is not { } access)
                {
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                }

                context.Items[typeof(Access)] = access;
                return await next(invocation);
            });

        sessions.MapPost("", Start);
        DelegationEndpoints.Map(sessions, policy);
        sessions.MapGet("/decisions/{project}/{parentLane}/{childLane}", (string project, string parentLane, string childLane,
            Guid? after, HttpContext context, SessionStore store) =>
            store.Decisions(policy, Caller(context), project, parentLane, childLane, after) is { } page
                ? Results.Ok(page) : Results.NotFound());
        sessions.MapGet("/{sessionId:guid}", (Guid sessionId, HttpContext context, SessionStore store) =>
            ReadStatus(store.Status(Caller(context), sessionId)));
        sessions.MapGet("/by-mutation/{project}/{mutationId:guid}", (string project, Guid mutationId,
            HttpContext context, SessionStore store) => ReadStatus(store.Lookup(Caller(context), project, mutationId)));
        sessions.MapGet("", List);
        sessions.MapPost("/{sessionId:guid}/cancel", Cancel);
        sessions.MapGet("/{sessionId:guid}/result", (Guid sessionId, HttpContext context, SessionStore store) =>
            store.ReadResults(Caller(context), sessionId) is { } result ? Results.Ok(result) : Results.NotFound());
        sessions.MapGet("/{sessionId:guid}/jobs/{jobId:guid}/artifacts/{name}", (Guid sessionId, Guid jobId, string name,
            HttpContext context, SessionStore store) => store.ReadArtifact(Caller(context), sessionId, jobId, name) is { } artifact
                ? Results.Ok(artifact)
                : Results.NotFound());
        sessions.MapPost("/{sessionId:guid}/result/accept", (Guid sessionId, AcceptResult request, HttpContext context,
            SessionStore store) => store.Accept(Caller(context), sessionId, request) switch
            {
                (SessionStore.ResultOutcome.Accepted, var receipt) => Results.Ok(receipt),
                (SessionStore.ResultOutcome.Invalid, _) => Results.BadRequest(),
                (SessionStore.ResultOutcome.Conflict, _) => Results.Conflict(),
                _ => Results.NotFound()
            });
    }

    private static Access Caller(HttpContext context) => (Access)context.Items[typeof(Access)]!;

    private static IResult Start(StartSession request, HttpContext context, SessionStore store)
    {
        if (!request.IsValid())
        {
            return Results.BadRequest();
        }

        var admission = store.Start(Caller(context), request);
        return admission.Outcome switch
        {
            SessionStore.AdmissionOutcome.Created =>
                Results.Created($"{SessionContract.Route}/{admission.Session!.SessionId:D}", admission.Session),
            SessionStore.AdmissionOutcome.Replayed => Results.Ok(admission.Session),
            SessionStore.AdmissionOutcome.Conflict => Results.Conflict(),
            SessionStore.AdmissionOutcome.Capacity => Results.StatusCode(StatusCodes.Status429TooManyRequests),
            _ => Results.StatusCode(StatusCodes.Status403Forbidden)
        };
    }

    private static IResult List(string project, Guid? after, int? limit, HttpContext context, SessionStore store)
    {
        if (limit is < 1 or > 50)
        {
            return Results.BadRequest();
        }

        var access = Caller(context);
        return access.HasGrant(project, "read")
            ? Results.Ok(store.List(access, project, after, limit ?? 20))
            : Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    private static IResult ReadStatus(SessionStatus? status) =>
        status is null ? Results.NotFound() : Results.Ok(status);

    private static IResult Cancel(Guid sessionId, CancelSession request, HttpContext context, SessionStore store)
    {
        if (request.MutationId == Guid.Empty)
        {
            return Results.BadRequest();
        }

        return store.Cancel(Caller(context), sessionId, request.MutationId) switch
        {
            { Outcome: SessionStore.CancelOutcome.Accepted, Session: var status } => Results.Ok(status),
            { Outcome: SessionStore.CancelOutcome.Conflict } => Results.Conflict(),
            _ => Results.NotFound()
        };
    }
}
