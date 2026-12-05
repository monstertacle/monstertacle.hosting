using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Monstertacle.Hosting.Contracts;
using Monstertacle.Hosting.Security;

namespace Monstertacle.Hosting.McpHost;

internal sealed class DecisionTools
{
    [McpServerTool(Name = "project_decisions", UseStructuredContent = true, ReadOnly = true)]
    [Description("Read observed delegated child failures for an enrolled project and ordered lane pair. Resume with nextCursor.")]
    public static Task<DecisionPage> Read(string project, string parentLane, string childLane, BrokerSessionClient broker,
        CancellationToken cancellationToken, Guid? after = null)
    {
        if (!new[] { project, parentLane, childLane }.All(BrokerPolicy.ValidName))
            throw new McpException("The enrolled project and lane names are required.");
        var route = $"{SessionContract.Route}/decisions/{project}/{parentLane}/{childLane}";
        if (after is { } cursor) route += $"?after={cursor:D}";
        return broker.Send<DecisionPage>(HttpMethod.Get, route, null, cancellationToken);
    }
}
