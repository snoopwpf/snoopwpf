using System;
using System.Collections.Generic;
using System.Linq;
using Cake.Common;
using Cake.Common.Build;
using Cake.Common.Diagnostics;
using Cake.Common.Tools.GitVersion;
using Cake.Common.Tools.VSWhere;
using Cake.Common.Tools.VSWhere.Latest;
using Cake.Core;
using Cake.Core.IO;
using Cake.Frosting;

public sealed class BuildContext : FrostingContext
{
    public const string ProjectName = "Snoop";

    public const string MasterBranch = "master";

    public const string WixUIExtension = "WixToolset.UI.wixext/7.0.0";

    public static readonly string FenceOutput = "".PadLeft(30, '#');

    public BuildContext(ICakeContext context)
        : base(context)
    {
        RootDirectory = context.Environment.WorkingDirectory;
        IsLocalBuild = context.BuildSystem().IsLocalBuild;

        BuildConfiguration = context.Argument("configuration", IsLocalBuild ? "Debug" : "Release");

        Solution = RootDirectory.CombineWithFilePath("Snoop.sln");
        TestHarnessSolution = RootDirectory.CombineWithFilePath("TestHarnesses/TestHarnesses.sln");

        GenericInjectorProject = RootDirectory.CombineWithFilePath("Snoop.GenericInjector/Snoop.GenericInjector.vcxproj");
        CoreTestsProject = RootDirectory.CombineWithFilePath("Snoop.Core.Tests/Snoop.Core.Tests.csproj");
        Win32ClockProject = RootDirectory.CombineWithFilePath("TestHarnesses/Win32ToWPFInterop/Win32Clock/win32clock.vcxproj");

        BuildBinDirectory = RootDirectory.Combine("bin");
        CurrentBuildOutputDirectory = BuildBinDirectory.Combine(BuildConfiguration);
        ArtifactsDirectory = context.Argument("artifacts-directory", RootDirectory.Combine("artifacts").FullPath);
        OutputDirectory = RootDirectory.Combine("output");
        ChocolateyDirectory = RootDirectory.Combine("chocolatey");
        TestResultDirectory = OutputDirectory.Combine("test-results");
        TemporaryDirectory = RootDirectory.Combine(".tmp");

        SignPathAuthToken = GetParameter("SignPathAuthToken");
        SignPathOrganizationId = GetParameter("SignPathOrganizationId", "622164c8-36db-41ab-b5fd-7967c501ce93");
        SignPathProjectSlug = GetParameter("SignPathProjectSlug", "snoopwpf");
        SignPathSigningPolicySlug = GetParameter("SignPathSigningPolicySlug", "release-signing");
    }

    public DirectoryPath RootDirectory { get; }

    public bool IsLocalBuild { get; }

    /// <summary>
    /// Configuration to build - Default is 'Debug' (local) or 'Release' (server).
    /// </summary>
    public string BuildConfiguration { get; }

    public FilePath Solution { get; }

    public FilePath TestHarnessSolution { get; }

    public FilePath GenericInjectorProject { get; }

    public FilePath CoreTestsProject { get; }

    public FilePath Win32ClockProject { get; }

    public DirectoryPath BuildBinDirectory { get; }

    public DirectoryPath CurrentBuildOutputDirectory { get; }

    public DirectoryPath ArtifactsDirectory { get; }

    public DirectoryPath OutputDirectory { get; }

    public DirectoryPath ChocolateyDirectory { get; }

    public DirectoryPath TestResultDirectory { get; }

    public DirectoryPath TemporaryDirectory { get; }

    public string? SignPathAuthToken { get; }

    public string? SignPathOrganizationId { get; }

    public string? SignPathProjectSlug { get; }

    public string? SignPathSigningPolicySlug { get; }

    public GitVersion? GitVersion { get; private set; }

    public string InformationalVersion => GitVersion?.InformationalVersion ?? "1.0.0";

    public string SemVer => GitVersion?.SemVer ?? "1.0.0";

    public string FullSemVer => GitVersion?.FullSemVer ?? "1.0.0";

    public string AssemblySemVer => GitVersion?.AssemblySemVer ?? "1.0.0";

    public string AssemblySemFileVer => GitVersion?.AssemblySemFileVer ?? "1.0.0";

    public string MajorMinorPatch => GitVersion?.MajorMinorPatch ?? "1.0.0";

    public void InitializeGitVersion()
    {
        try
        {
            GitVersion = this.GitVersion(new GitVersionSettings
            {
                NoFetch = true,
                NoCache = true,
                OutputType = GitVersionOutput.Json
            });
        }
        catch (Exception exception)
        {
            if (IsLocalBuild == false)
            {
                throw new Exception("Could not initialize GitVersion.", exception);
            }

            this.Warning("Could not initialize GitVersion: {0}", exception.Message);
        }
    }

    /// <summary>
    /// Resolves the full MSBuild, which is required to build the C++ projects.
    /// Prefers Visual Studio 2026 and falls back to the latest newer Visual Studio (including prereleases).
    /// Visual Studio 2026 is the minimum, as older versions can't use the .NET 11 SDK.
    /// Returns <c>null</c> to let Cake resolve MSBuild itself.
    /// </summary>
    public FilePath? ResolveMSBuildPath()
    {
        foreach (var version in new[] { "[18.0,19.0)", "18.0" })
        {
            var installationPath = this.VSWhereLatest(new VSWhereLatestSettings
            {
                Version = version,
                Requires = "Microsoft.Component.MSBuild",
                IncludePrerelease = true
            });

            var msbuildPath = installationPath?.CombineWithFilePath("MSBuild/Current/Bin/amd64/MSBuild.exe");

            if (msbuildPath is not null
                && FileSystem.Exist(msbuildPath))
            {
                return msbuildPath;
            }
        }

        return null;
    }

    public bool ShouldSign()
    {
        var appVeyor = this.AppVeyor();

        if (appVeyor.IsRunningOnAppVeyor == false
            || GitVersion is null
            || string.IsNullOrEmpty(SignPathAuthToken))
        {
            return false;
        }

        var branch = appVeyor.Environment.Repository.Branch;

        return branch is "main" or MasterBranch
               // Pre-Release or not?
               || FullSemVer.Contains('-', StringComparison.Ordinal) == false;
    }

    public void PushArtifact(FilePath file)
    {
        var appVeyor = this.AppVeyor();

        if (appVeyor.IsRunningOnAppVeyor)
        {
            appVeyor.UploadArtifact(file);
        }
    }

    private string? GetParameter(string name, string? defaultValue = null)
    {
        if (this.HasArgument(name))
        {
            return this.Argument<string>(name);
        }

        return this.EnvironmentVariable(name) ?? defaultValue;
    }
}

public sealed class BuildLifetime : FrostingLifetime<BuildContext>
{
    public override void Setup(BuildContext context, ISetupContext info)
    {
        context.InitializeGitVersion();

        context.Information("IsLocalBuild      : {0}", context.IsLocalBuild);
        context.Information("Configuration     : {0}", context.BuildConfiguration);

        context.Information("Informational     : {0}", context.InformationalVersion);
        context.Information("SemVer            : {0}", context.SemVer);
        context.Information("FullSemVer        : {0}", context.FullSemVer);
        context.Information("AssemblySemVer    : {0}", context.AssemblySemVer);
        context.Information("AssemblySemFileVer: {0}", context.AssemblySemFileVer);
        context.Information("MajorMinorPatch   : {0}", context.MajorMinorPatch);
    }

    public override void Teardown(BuildContext context, ITeardownContext info)
    {
    }
}
