# snoop-agent (prototype)

A command-line tool that lets coding agents look inside a running WPF app and act on it, built on Snoop's injector.

- `Snoop.Agent.Payload` is injected into the target with `Snoop.InjectorLauncher` (entry point `Snoop.Agent.AgentHost.Start`).
  It serves line-delimited JSON on the named pipe `snoop-agent-{pid}` and runs every command on the target's UI thread.
- `snoop-agent` injects the payload on first use (a temp copy, so the build output is never locked) and sends one command.

It works on the WPF object model, not UI Automation: it sees `x:Name`s, view model types and values, bindings and binding
errors even when the app turns automation peers off, and it renders screenshots from the visual tree, so covered or
minimized windows are captured correctly.

## Build

```powershell
& "C:\Program Files\Microsoft Visual Studio\18\Professional\MSBuild\Current\Bin\MSBuild.exe" Snoop.GenericInjector\Snoop.GenericInjector.vcxproj -p:Configuration=Release -p:Platform=x64
dotnet build Snoop.InjectorLauncher\Snoop.InjectorLauncher.csproj -c Release -p:PlatformTarget=x64 -p:RootBuild=False
dotnet build Snoop.Agent.Cli\Snoop.Agent.Cli.csproj -c Release
```

Everything lands in `bin\Release` (`snoop-agent.exe`, `Snoop.Agent.Payload.dll`, `Snoop.InjectorLauncher.x64.exe`, `Snoop.GenericInjector.x64.dll`).

## Use

```powershell
snoop-agent <pid> windows
snoop-agent <pid> tree depth=4
snoop-agent <pid> click 'target=#RecentProjectButton:nth(1)'
snoop-agent <pid> datacontext path=ProjectViewModel.IsLoaded
snoop-agent <pid> set 'target=RadTreeViewItem "Product"' property=IsExpanded value=True
snoop-agent <pid> execute 'target=RadTreeViewItem "Motor"' path=OpenCommand
snoop-agent <pid> screenshot file=C:\temp\app.png
snoop-agent <pid> bindingErrors
```

Run `snoop-agent` without arguments for all commands and the selector syntax.

## Limitations

- Development builds only: Snoop cannot inject into self-contained single-file apps.
- The payload can execute commands and set properties inside the target. Only use it on apps you are developing.
- `inspect` lists local values and bindings only; bindings set by styles or templates are not shown yet.
- No `wait` command yet: poll a `datacontext` path instead.
- Not an MCP server yet. Every command maps 1:1 to a tool, so wrapping it is straightforward.
