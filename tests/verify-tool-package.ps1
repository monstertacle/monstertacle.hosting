param(
    [string] $ExpectedVersion,
    [string] $PackageOutput,
    [switch] $ValidateIdentityOnly
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$packageId = 'Monstertacle.Hosting.Tool'
$project = Join-Path $PSScriptRoot '../src/Monstertacle.Hosting.Tool/Monstertacle.Hosting.Tool.csproj'
$properties = (dotnet msbuild $project -property:Configuration=Release '-getProperty:PackageId,PackageVersion,PackAsTool' | Out-String | ConvertFrom-Json).Properties
$version = $properties.PackageVersion
if ($properties.PackageId -cne $packageId -or $properties.PackAsTool -ne 'true') {
    throw "The project must pack the $packageId .NET tool."
}
if ($PSBoundParameters.ContainsKey('ExpectedVersion') -and $ExpectedVersion -cne $version) {
    throw "The expected version must match the project's package version ($version)."
}
if ($ValidateIdentityOnly) {
    return
}

$packageName = "$packageId.$version.nupkg"
$scratch = Join-Path ([IO.Path]::GetTempPath()) "hosting-tool-$([Guid]::NewGuid())"
$feed = Join-Path $scratch 'feed'
$originalPackages = $env:NUGET_PACKAGES
$originalCliHome = $env:DOTNET_CLI_HOME
$frameworks = @('net10.0', 'net11.0')

New-Item -ItemType Directory -Path $feed | Out-Null
try {
    dotnet pack $project -c Release --no-restore -o $feed
    $packages = @(Get-ChildItem -LiteralPath $feed -Force)
    if ($packages.Count -ne 1 -or $packages[0].PSIsContainer -or $packages[0].Name -cne $packageName) {
        throw "Pack must produce exactly $packageName."
    }
    $package = $packages[0].FullName
    $archive = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $entry = $archive.GetEntry("$packageId.nuspec")
        if ($null -eq $entry) {
            throw 'The package is missing the expected nuspec.'
        }
        $reader = [IO.StreamReader]::new($entry.Open())
        try {
            [xml] $nuspec = $reader.ReadToEnd()
        } finally {
            $reader.Dispose()
        }
        $metadata = $nuspec.package.metadata
        if ($metadata.id -cne $packageId -or $metadata.version -cne $version -or
            $metadata.packageTypes.packageType.name -cne 'DotnetTool') {
            throw 'The nuspec does not match the expected tool identity.'
        }
        $settings = @($archive.Entries |
            Where-Object Name -CEQ 'DotnetToolSettings.xml' |
            ForEach-Object FullName | Sort-Object)
        $expectedSettings = $frameworks | ForEach-Object { "tools/$_/any/DotnetToolSettings.xml" }
        if (Compare-Object $expectedSettings $settings -CaseSensitive) {
            throw 'The package must contain tool entry points for exactly .NET 10 and .NET 11.'
        }
        foreach ($framework in $frameworks) {
            foreach ($file in @("$packageId.dll", 'Monstertacle.Hosting.Contracts.dll', "$packageId.runtimeconfig.json")) {
                if ($null -eq $archive.GetEntry("tools/$framework/any/$file")) {
                    throw "The $framework tool is missing $file."
                }
            }
        }
    } finally {
        $archive.Dispose()
    }

    $manifest = @{
        version = 1
        isRoot = $true
        tools = @{
            'monstertacle.hosting.tool' = @{
                version = $version
                commands = @('monstertacle-hosting')
            }
        }
    } | ConvertTo-Json -Depth 5
    $feedXml = [Security.SecurityElement]::Escape($feed)
    $nugetConfig = "<configuration><packageSources><clear/><add key=`"local`" value=`"$feedXml`" /></packageSources></configuration>"
    $sdkConfigurations = @{
        'net10.0' = '{"sdk":{"version":"10.0.100","rollForward":"latestFeature","allowPrerelease":false}}'
        'net11.0' = Get-Content (Join-Path $PSScriptRoot '../global.json') -Raw
    }

    foreach ($framework in $frameworks) {
        $consumer = Join-Path $scratch $framework
        $config = Join-Path $consumer '.config'
        New-Item -ItemType Directory -Path $config | Out-Null
        $manifest | Set-Content (Join-Path $config 'dotnet-tools.json')
        $nugetConfig | Set-Content (Join-Path $consumer 'NuGet.Config')
        $sdkConfigurations[$framework] | Set-Content (Join-Path $consumer 'global.json')
        Push-Location $consumer
        try {
            $env:NUGET_PACKAGES = Join-Path $consumer 'packages'
            $env:DOTNET_CLI_HOME = Join-Path $consumer 'cli'
            Write-Host "Restoring and running $packageName with $framework SDK."
            dotnet tool restore --configfile NuGet.Config
            $helpText = dotnet tool run monstertacle-hosting -- --help
            if ($helpText -notlike '*monstertacle-hosting submit*status*lookup*') {
                throw "The restored $framework tool did not provide the expected help."
            }
        } finally {
            Pop-Location
        }
    }

    if ($PackageOutput) {
        New-Item -ItemType Directory -Path $PackageOutput -Force | Out-Null
        if (Get-ChildItem -LiteralPath $PackageOutput -Force) {
            throw 'The artifact staging directory must be empty.'
        }
        Move-Item -LiteralPath $package -Destination $PackageOutput
    }
} finally {
    $env:NUGET_PACKAGES = $originalPackages
    $env:DOTNET_CLI_HOME = $originalCliHome
    Remove-Item -LiteralPath $scratch -Recurse -Force
}
