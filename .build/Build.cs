using System;
using System.IO;
using System.Linq;
using System.Text;
using Cake.Core.IO;
using Cake.Frosting;

public static class Program
{
    public const string GitVersionToolVersion = "6.5.1";

    public static int Main(string[] args)
    {
        // CI systems (e.g. AppVeyor) read the build output as UTF-8.
        // Without this, the output is written using the console code page, which scrambles non-ASCII characters (e.g. the task summary table).
        // On Windows this also switches the console code page, so child processes sharing the console write UTF-8, too.
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        var rootDirectory = FindRootDirectory();

        return new CakeHost()
            .UseContext<BuildContext>()
            .UseLifetime<BuildLifetime>()
            .UseWorkingDirectory(rootDirectory)
            .ConfigureServices(services => services.UseToolPath(new DirectoryPath(rootDirectory).Combine(".tmp/tools")))
            .InstallTool(new Uri($"dotnet:?package=GitVersion.Tool&version={GitVersionToolVersion}"))
            .Run(NormalizeArguments(args));
    }

    /// <summary>
    /// Allows calling the build with the target as the first positional argument (e.g. "build.cmd CI"),
    /// which gets translated to "--target CI".
    /// </summary>
    private static string[] NormalizeArguments(string[] args)
    {
        if (args.Length > 0
            && args[0].StartsWith('-', StringComparison.Ordinal) == false)
        {
            return new[] { "--target", args[0] }.Concat(args.Skip(1)).ToArray();
        }

        return args;
    }

    private static string FindRootDirectory()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);

            while (directory is not null)
            {
                if (File.Exists(System.IO.Path.Combine(directory.FullName, "Snoop.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException("Could not find the repository root directory (directory containing Snoop.sln).");
    }
}
