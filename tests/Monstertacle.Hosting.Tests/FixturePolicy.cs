using System.Text.Json;
using static Monstertacle.Hosting.Tests.BrokerTestIdentity;

namespace Monstertacle.Hosting.Tests;

internal sealed class FixturePolicy(string directory)
{
    public string FilePath => Path.Combine(directory, "policy.json");

    public void SetPeople(params string[] names) => SetPeopleWithLanes(names, ["primary", "secondary"]);

    public void SetConcurrentOwners()
    {
        var projects = new[]
        {
            new { id = "first-project", lane = "primary", owner = "first" },
            new { id = "second-project", lane = "secondary", owner = "second" }
        };
        Write(JsonSerializer.Serialize(new
        {
            version = 1,
            projects = projects.Select(project => new { project.id, lanes = new[] { project.lane } }),
            people = projects.Select(person => new
            {
                id = person.owner,
                identities = new[] { new { issuer = Issuer, subject = person.owner } },
                grants = projects.Select(project => new
                {
                    project = project.id,
                    lane = project.lane,
                    actions = person.owner == project.owner
                        ? new[] { "start", "read", "result", "artifact" }
                        : new[] { "read", "result", "artifact" }
                })
            })
        }));
    }

    public void SetPeopleWithLanes(string[] names, string[] lanes) => Write(JsonSerializer.Serialize(new
    {
        version = 1,
        projects = new[] { new { id = "demo", lanes = new[] { "primary", "secondary" } } },
        people = names.Select(name => new
        {
            id = name,
            identities = new[] { new { issuer = Issuer, subject = name } },
            grants = lanes.Select(lane =>
                new { project = "demo", lane, actions = new[] { "start", "read", "cancel", "result", "artifact", "accept-result" } })
        })
    }));

    public void Write(string? content)
    {
        if (content is null)
        {
            File.Delete(FilePath);
            return;
        }

        File.WriteAllText(FilePath + ".new", content);
        File.Move(FilePath + ".new", FilePath, overwrite: true);
    }
}
