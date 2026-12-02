using Monstertacle.Hosting.Security;
using Microsoft.Data.Sqlite;
using Monstertacle.Hosting.Contracts;
using Worker = Monstertacle.Hosting.ControlPlane.WorkerRegistrations.WorkerIdentity;

namespace Monstertacle.Hosting.ControlPlane;

public static class BrokerApplication
{
    public static WebApplication Build(WebApplicationBuilder builder)
    {
        var authentication = new BrokerAuthentication(builder.Configuration);
        authentication.Configure(builder);
        builder.Services.AddSingleton(new BrokerPolicy(builder.Configuration.GetSection("Broker"), authentication.WorkloadIssuer));
        builder.Services.AddSingleton<SessionStore>();

        var app = builder.Build();
        _ = app.Services.GetRequiredService<SessionStore>();
        var policy = app.Services.GetRequiredService<BrokerPolicy>();

        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(SessionContract.Route))
            {
                context.Response.Headers.CacheControl = "no-store";
                if (!authentication.IsEdgeRequest(context))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
            }
            else if (context.Request.Path.StartsWithSegments(WorkerContract.Route))
            {
                context.Response.Headers.CacheControl = "no-store";
                if (authentication.Worker(context) is not { } worker)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                context.Items[typeof(Worker)] = worker;
            }

            try
            {
                await next(context);
            }
            catch (SqliteException error) when ((error.SqliteErrorCode is 5 or 6) && !context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            }
        });
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet("/health/live", () => Results.NoContent());

        SessionEndpoints.Map(app, policy);
        WorkerEndpoints.Map(app, policy);

        return app;
    }
}
