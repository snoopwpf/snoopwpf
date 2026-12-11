using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Cake.Common;
using Cake.Common.Diagnostics;
using Cake.Common.IO;
using Cake.Common.Tools.DotNet;
using Cake.Common.Tools.DotNet.Build;
using Cake.Common.Tools.DotNet.MSBuild;
using Cake.Common.Tools.DotNet.Restore;
using Cake.Common.Tools.DotNet.Test;
using Cake.Common.Tools.MSBuild;
using Cake.Core.IO;
using Cake.Frosting;

[TaskName("Default")]
[IsDependentOn(typeof(CompileTask))]
public sealed class DefaultTask : FrostingTask<BuildContext>
{
}

[TaskName("CleanOutput")]
public sealed class CleanOutputTask : FrostingTask<BuildContext>
{
    public override void Run(BuildContext context)
    {
        context.EnsureDirectoryExists(context.ArtifactsDirectory);
        context.CleanDirectory(context.ArtifactsDirectory);
    }
}

[TaskName("Restore")]
public sealed class RestoreTask : FrostingTask<BuildContext>
{
    public override void Run(BuildContext context)
    {
        context.Exec("dotnet", "tool restore");

        context.Exec("dotnet", "wix eula accept wix7");

        context.Exec("dotnet", $"wix extension add {BuildContext.WixUIExtension}");

        context.DotNetRestore(context.Solution.FullPath);

        context.DotNetRestore(context.TestHarnessSolution.FullPath);
    }
}

[TaskName("XamlStyler")]
[IsDependentOn(typeof(RestoreTask))]
public sealed class XamlStylerTask : FrostingTask<BuildContext>
{
    public override void Run(BuildContext context)
    {
        context.Exec("dotnet", $"xstyler --recursive --directory \"{context.RootDirectory.FullPath}\"");
    }
}

[TaskName("Compile")]
[IsDependentOn(typeof(RestoreTask))]
[IsDependentOn(typeof(XamlStylerTask))]
public sealed class CompileTask : FrostingTask<BuildContext>
{
    public override void Run(BuildContext context)
    {
        context.MSBuild(context.GenericInjectorProject, context.CreateNativeMSBuildSettings());

        context.DotNetBuild(context.Solution.FullPath, new DotNetBuildSettings
        {
            Configuration = "CI_" + context.BuildConfiguration,
            Verbosity = DotNetVerbosity.Minimal,
            MSBuildSettings = new DotNetMSBuildSettings()
                .SetAssemblyVersion(context.AssemblySemVer)
                .SetFileVersion(context.AssemblySemVer)
                .SetInformationalVersion(context.InformationalVersion)
        });
    }
}

[TaskName("CompileTestHarnesses")]
[IsDependentOn(typeof(RestoreTask))]
public sealed class CompileTestHarnessesTask : FrostingTask<BuildContext>
{
    public override void Run(BuildContext context)
    {
        context.DotNetBuild(context.TestHarnessSolution.FullPath, new DotNetBuildSettings
        {
            Configuration = context.BuildConfiguration,
            Verbosity = DotNetVerbosity.Minimal,
            NoRestore = true,
            MSBuildSettings = new DotNetMSBuildSettings()
                .SetAssemblyVersion(context.AssemblySemVer)
                .SetInformationalVersion(context.InformationalVersion)
        });

        context.MSBuild(context.Win32ClockProject, context.CreateNativeMSBuildSettings());
    }
}

/// <remarks>
/// Does not depend on <see cref="CompileTask"/> on purpose, as tests are run without building.
/// </remarks>
[TaskName("Test")]
public sealed class TestTask : FrostingTask<BuildContext>
{
    public override void Run(BuildContext context)
    {
        context.DotNetTest(context.CoreTestsProject.FullPath, new DotNetTestSettings
        {
            Configuration = context.BuildConfiguration,
            Verbosity = DotNetVerbosity.Normal,
            Loggers = { "trx" },
            NoBuild = true,
            ResultsDirectory = context.TestResultDirectory
        });
    }
}

[TaskName("Pack")]
[IsDependentOn(typeof(CleanOutputTask))]
[IsDependentOn(typeof(CompileTask))]
public sealed class PackTask : FrostingTask<BuildContext>
{
    public override void Run(BuildContext context)
    {
        var projectName = BuildContext.ProjectName;

        // Generate ignore files to prevent chocolatey from generating shims for them
        foreach (var launcher in context.GetFiles($"{context.CurrentBuildOutputDirectory.FullPath}/{projectName}.InjectorLauncher.*.exe"))
        {
            using var _ = File.Create(launcher.FullPath + ".ignore");
        }

        var nuspec = context.ChocolateyDirectory.CombineWithFilePath($"{projectName}.nuspec");
        context.Exec("choco", $"pack \"{nuspec.FullPath}\" --version {context.SemVer} configuration={context.BuildConfiguration} --outputdirectory \"{context.ArtifactsDirectory.FullPath}\"");

        var nupkg = context.ArtifactsDirectory.CombineWithFilePath($"{projectName}.{context.SemVer}.nupkg");
        context.WriteCheckSum(nupkg);
        context.PushArtifact(nupkg);

        var tempDirectory = context.TemporaryDirectory.Combine($"{projectName}Pack");
        context.EnsureDirectoryExists(tempDirectory);
        context.CleanDirectory(tempDirectory);

        context.Unzip(nupkg, tempDirectory);

        var toolsDirectory = tempDirectory.Combine("tools");
        var files = context.GetFiles($"{toolsDirectory.FullPath}/**/*")
            .Where(x => x.GetFilename().FullPath.Contains("chocolatey", StringComparison.OrdinalIgnoreCase) == false
                        && x.GetFilename().FullPath != "VERIFICATION.txt")
            .ToList();

        var zip = context.ArtifactsDirectory.CombineWithFilePath($"{projectName}.{context.SemVer}.zip");
        context.Zip(toolsDirectory, zip, files);
        context.WriteCheckSum(zip);
        context.PushArtifact(zip);
    }
}

[TaskName("Setup")]
[IsDependentOn(typeof(CleanOutputTask))]
[IsDependentOn(typeof(CompileTask))]
public sealed class SetupTask : FrostingTask<BuildContext>
{
    public override void Run(BuildContext context)
    {
        var projectName = BuildContext.ProjectName;
        var buildOutput = context.CurrentBuildOutputDirectory.FullPath;
        var msi = context.ArtifactsDirectory.CombineWithFilePath($"{projectName}.{context.SemVer}.msi");

        context.Exec("dotnet", $"wix build -bindpath \"{buildOutput}\" -bindpath BuildOutput=\"{buildOutput}\" -define ProductVersion=\"{context.MajorMinorPatch}\" -ext {BuildContext.WixUIExtension} -o \"{msi.FullPath}\" -nologo {projectName}.wxs");

        context.WriteCheckSum(msi);
        context.PushArtifact(msi);
    }
}

[TaskName("SignArtifacts")]
public sealed class SignArtifactsTask : AsyncFrostingTask<BuildContext>
{
    public override bool ShouldRun(BuildContext context) => context.ShouldSign();

    public override async Task RunAsync(BuildContext context)
    {
        var zip = context.ArtifactsDirectory.CombineWithFilePath($"{BuildContext.ProjectName}.Sign.{context.SemVer}.zip");
        var files = context.GetFiles($"{context.ArtifactsDirectory.FullPath}/**/*").ToList();
        context.Zip(context.ArtifactsDirectory, zip, files);
        context.PushArtifact(zip);

        var result = await SignPathTasks.GetSigningRequestUrlViaAppVeyor(
            context,
            context.SignPathAuthToken!,
            context.SignPathOrganizationId!,
            context.SignPathProjectSlug!,
            context.SignPathSigningPolicySlug!);
        context.Information("Signing request: {0}", result);
    }
}

// ReSharper disable once InconsistentNaming
[TaskName("CI")]
[IsDependentOn(typeof(CompileTask))]
[IsDependentOn(typeof(TestTask))]
[IsDependentOn(typeof(PackTask))]
[IsDependentOn(typeof(SetupTask))]
[IsDependentOn(typeof(SignArtifactsTask))]
public sealed class CITask : FrostingTask<BuildContext>
{
}

public static class BuildContextExtensions
{
    public static void Exec(this BuildContext context, string tool, string arguments)
    {
        context.Information("> {0} {1}", tool, arguments);

        var exitCode = context.StartProcess(tool, new ProcessSettings { Arguments = arguments });

        if (exitCode != 0)
        {
            throw new Exception($"Process '{tool} {arguments}' exited with code {exitCode}.");
        }
    }

    public static MSBuildSettings CreateNativeMSBuildSettings(this BuildContext context)
    {
        var settings = new MSBuildSettings
        {
            ToolPath = context.ResolveMSBuildPath(),
            MSBuildPlatform = MSBuildPlatform.x64,
            Configuration = context.BuildConfiguration,
            PlatformTarget = PlatformTarget.Win32,
            Restore = false,
            Verbosity = Cake.Core.Diagnostics.Verbosity.Minimal
        };

        return settings
            .WithProperty("AssemblyVersion", context.AssemblySemVer)
            .WithProperty("InformationalVersion", context.InformationalVersion);
    }

    public static void WriteCheckSum(this BuildContext context, FilePath file)
    {
        var checkSum = FileHelper.SHA256CheckSum(file.FullPath);
        context.Information(BuildContext.FenceOutput);
        context.Information("CheckSum for \"{0}\".", file.FullPath);
        context.Information("SHA256 \"{0}\".", checkSum);
        var checkSumFile = file.FullPath + ".sha256";
        File.WriteAllText(checkSumFile, checkSum);
        context.PushArtifact(checkSumFile);
        context.Information(BuildContext.FenceOutput);
    }
}
