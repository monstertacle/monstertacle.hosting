# Monstertacle Hosting Tool

Submit and recover Monstertacle Hosting MCP sessions from GitHub Actions.
The package contains tool executables for .NET 10 and .NET 11. Install
with either SDK and use the matching runtime.

Run `dotnet new tool-manifest` if the repository has no tool manifest.
Install the pinned tool and inspect the available commands.

```sh
dotnet tool install --local Monstertacle.Hosting.Tool --version 0.1.1
dotnet tool run monstertacle-hosting -- --help
```

In an existing checkout with the tool already pinned, run `dotnet tool restore`.
Configure the GitHub workload identity, external token exchange and Hosting
project grants using the [CI workload guide](https://github.com/monstertacle/monstertacle.hosting/blob/main/deploy/ci-workload/README.md).
