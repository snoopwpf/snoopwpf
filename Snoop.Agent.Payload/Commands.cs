namespace Snoop.Agent;

using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>
/// Commands executed on the target's UI thread. Elements are addressed by refs ("e12") that stay stable for the
/// lifetime of the element, or by simple selectors: "#NameOrAutomationId", "TypeName", "TypeName \"text\"", with an
/// optional ":nth(n)" suffix (1-based).
/// </summary>
internal static class Commands
{
    private const int MaxLines = 400;

    private static readonly ConditionalWeakTable<DependencyObject, string> Refs = new();
    private static readonly Dictionary<string, WeakReference<DependencyObject>> RefLookup = new();
    private static int nextRef;

    private static readonly HashSet<string> LayoutTypes = new(StringComparer.Ordinal)
    {
        "Border", "Grid", "StackPanel", "DockPanel", "WrapPanel", "Canvas", "ContentPresenter", "ItemsPresenter",
        "AdornerDecorator", "AdornerLayer", "Decorator", "ScrollContentPresenter", "VirtualizingStackPanel",
        "Rectangle", "Path", "Ellipse", "Line", "Viewbox", "UniformGrid", "LayoutTransformControl"
    };

    public static JsonNode Execute(string command, JsonObject request)
    {
        switch (command.ToUpperInvariant())
        {
            case "PING":
                return new JsonObject { ["result"] = "pong", ["pid"] = Environment.ProcessId };
            case "WINDOWS":
                return Windows();
            case "TREE":
                return Tree(request);
            case "FIND":
                return Find(request);
            case "INSPECT":
                return Inspect(request);
            case "DATACONTEXT":
                return DataContext(request);
            case "BINDINGERRORS":
                return BindingErrors(request);
            case "SCREENSHOT":
                return Screenshot(request);
            case "EXECUTE":
                return ExecuteCommand(request);
            case "SET":
                return SetProperty(request);
            case "CLICK":
                return Click(request);
            default:
                return JsonNode.Parse(AgentHost.Error("UNKNOWN_COMMAND", "Commands: ping, windows, tree, find, inspect, datacontext, bindingErrors, screenshot, execute, set, click."))!;
        }
    }

    private static JsonNode Windows()
    {
        var list = new JsonArray();
        foreach (Window window in Application.Current.Windows)
        {
            list.Add(new JsonObject
            {
                ["ref"] = RefOf(window),
                ["type"] = window.GetType().FullName,
                ["title"] = window.Title,
                ["isVisible"] = window.IsVisible,
                ["isActive"] = window.IsActive,
                ["isMain"] = ReferenceEquals(window, Application.Current.MainWindow),
                ["dataContext"] = window.DataContext?.GetType().FullName
            });
        }

        return new JsonObject { ["windows"] = list };
    }

    private static JsonNode Tree(JsonObject request)
    {
        var root = ResolveTarget(request, out var error);
        if (root is null)
        {
            return error!;
        }

        var depth = request["depth"]?.GetValue<int>() ?? 6;
        var logical = string.Equals(request["kind"]?.ToString(), "logical", StringComparison.OrdinalIgnoreCase);
        var full = request["full"]?.GetValue<bool>() ?? false;
        var text = new StringBuilder();
        var lines = 0;
        WriteTree(root, 0, depth, logical, full, text, ref lines);
        if (lines >= MaxLines)
        {
            text.AppendLine("... output truncated; narrow it with target= and depth=");
        }

        return new JsonObject { ["text"] = text.ToString() };
    }

    private static void WriteTree(DependencyObject element, int indent, int depthLeft, bool logical, bool full, StringBuilder text, ref int lines)
    {
        if (lines >= MaxLines)
        {
            return;
        }

        var show = full || indent == 0 || IsInteresting(element);
        var childIndent = indent;
        if (show)
        {
            text.Append(' ', indent * 2).Append("- ").AppendLine(Describe(element));
            lines++;
            childIndent = indent + 1;
            depthLeft--;
        }

        var children = Children(element, logical).ToList();
        if (depthLeft < 0)
        {
            if (children.Count > 0)
            {
                text.Append(' ', childIndent * 2).Append("- ... ").Append(children.Count).Append(" children (target=").Append(RefOf(element)).AppendLine(")");
                lines++;
            }

            return;
        }

        foreach (var child in children)
        {
            WriteTree(child, childIndent, depthLeft, logical, full, text, ref lines);
        }
    }

    private static bool IsInteresting(DependencyObject element)
    {
        if (element is FrameworkElement { Visibility: not Visibility.Visible })
        {
            return false;
        }

        if (!LayoutTypes.Contains(element.GetType().Name))
        {
            return true;
        }

        return element is FrameworkElement frameworkElement
               && (!string.IsNullOrEmpty(frameworkElement.Name) || !string.IsNullOrEmpty(AutomationProperties.GetAutomationId(frameworkElement)));
    }

    private static JsonNode Find(JsonObject request)
    {
        var selector = request["selector"]?.ToString() ?? string.Empty;
        var matches = Match(selector, ScopeRoots(request)).Take(50).Select(x => (JsonNode?)JsonValue.Create(Describe(x))).ToArray();
        return new JsonObject { ["count"] = matches.Length, ["matches"] = new JsonArray(matches) };
    }

    private static JsonNode Inspect(JsonObject request)
    {
        var element = ResolveTarget(request, out var error);
        if (element is null)
        {
            return error!;
        }

        var result = new JsonObject
        {
            ["ref"] = RefOf(element),
            ["type"] = element.GetType().FullName,
            ["summary"] = Describe(element)
        };

        if (element is FrameworkElement frameworkElement)
        {
            result["name"] = frameworkElement.Name;
            result["automationId"] = AutomationProperties.GetAutomationId(frameworkElement);
            result["automationName"] = AutomationProperties.GetName(frameworkElement);
            result["isVisible"] = frameworkElement.IsVisible;
            result["isEnabled"] = frameworkElement.IsEnabled;
            result["actualSize"] = $"{frameworkElement.ActualWidth:0}x{frameworkElement.ActualHeight:0}";
            result["dataContext"] = frameworkElement.DataContext?.GetType().FullName;
            result["validationErrors"] = new JsonArray(Validation.GetErrors(frameworkElement).Select(x => (JsonNode?)JsonValue.Create(x.ErrorContent?.ToString())).ToArray());
        }

        var bindings = new JsonArray();
        var localValues = new JsonArray();
        var enumerator = element.GetLocalValueEnumerator();
        while (enumerator.MoveNext())
        {
            var entry = enumerator.Current;
            var expression = BindingOperations.GetBindingExpressionBase(element, entry.Property);
            if (expression is not null)
            {
                bindings.Add(DescribeBinding(element, entry.Property, expression));
            }
            else if (localValues.Count < 40)
            {
                localValues.Add($"{entry.Property.Name}={Format(entry.Value)}");
            }
        }

        result["bindings"] = bindings;
        result["localValues"] = localValues;
        return result;
    }

    private static JsonObject DescribeBinding(DependencyObject element, DependencyProperty property, BindingExpressionBase expression)
    {
        var binding = new JsonObject
        {
            ["property"] = property.Name,
            ["status"] = expression.Status.ToString(),
            ["value"] = Format(element.GetValue(property)),
            ["hasError"] = expression.HasError
        };

        if (expression is BindingExpression bindingExpression)
        {
            binding["path"] = bindingExpression.ParentBinding.Path?.Path;
            binding["mode"] = bindingExpression.ParentBinding.Mode.ToString();
            binding["source"] = bindingExpression.DataItem?.GetType().Name;
        }

        if (expression.HasError)
        {
            binding["error"] = expression.ValidationError?.ErrorContent?.ToString();
        }

        return binding;
    }

    private static JsonNode DataContext(JsonObject request)
    {
        var element = ResolveTarget(request, out var error);
        if (element is null)
        {
            return error!;
        }

        object? value = (element as FrameworkElement)?.DataContext ?? (element as FrameworkContentElement)?.DataContext;
        var path = request["path"]?.ToString() ?? string.Empty;
        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryGetMember(value, segment, out value, out var message))
            {
                return JsonNode.Parse(AgentHost.Error("PATH_NOT_FOUND", message))!;
            }
        }

        return new JsonObject { ["path"] = path, ["value"] = DescribeObject(value, request["items"]?.GetValue<int>() ?? 30) };
    }

    private static bool TryGetMember(object? current, string segment, out object? value, out string message)
    {
        value = null;
        message = string.Empty;
        if (current is null)
        {
            message = $"'{segment}': value is null.";
            return false;
        }

        var name = segment;
        int? index = null;
        var bracket = segment.IndexOf('[', StringComparison.Ordinal);
        if (bracket >= 0 && segment.EndsWith("]", StringComparison.Ordinal))
        {
            name = segment.Substring(0, bracket);
            index = int.Parse(segment.Substring(bracket + 1, segment.Length - bracket - 2), System.Globalization.CultureInfo.InvariantCulture);
        }

        if (name.Length > 0)
        {
            var property = current.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            if (property is null || property.GetIndexParameters().Length > 0)
            {
                message = $"'{name}' is not a public property of {current.GetType().FullName}.";
                return false;
            }

            current = property.GetValue(current);
        }

        if (index is not null)
        {
            if (current is not IEnumerable enumerable)
            {
                message = $"'{segment}': value is not a collection.";
                return false;
            }

            current = enumerable.Cast<object?>().Skip(index.Value).FirstOrDefault();
        }

        value = current;
        return true;
    }

    private static JsonNode? DescribeObject(object? value, int maxItems)
    {
        if (value is null || IsScalar(value))
        {
            return Format(value);
        }

        var result = new JsonObject { ["type"] = value.GetType().FullName };
        if (value is IEnumerable enumerable)
        {
            var items = enumerable.Cast<object?>().ToList();
            result["count"] = items.Count;
            result["items"] = new JsonArray(items.Take(maxItems).Select(x => (JsonNode?)JsonValue.Create(ShortText(x))).ToArray());
            return result;
        }

        var properties = new JsonObject();
        foreach (var property in value.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.GetCustomAttribute<BrowsableAttribute>()?.Browsable == false)
            {
                continue;
            }

            try
            {
                var propertyValue = property.GetValue(value);
                properties[property.Name] = propertyValue switch
                {
                    null => null,
                    ICommand command => $"[command canExecute={SafeCanExecute(command)}]",
                    ICollection collection => $"[{propertyValue.GetType().Name} count={collection.Count}]",
                    _ when IsScalar(propertyValue) => Format(propertyValue),
                    _ => "[" + propertyValue.GetType().Name + "]"
                };
            }
            catch (Exception exception)
            {
                properties[property.Name] = "[error: " + (exception.InnerException ?? exception).GetType().Name + "]";
            }
        }

        result["properties"] = properties;
        return result;
    }

    private static JsonNode BindingErrors(JsonObject request)
    {
        var errors = BindingErrorCollector.Snapshot(request["clear"]?.GetValue<bool>() ?? false);
        return new JsonObject { ["count"] = errors.Count, ["errors"] = new JsonArray(errors.TakeLast(50).Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()) };
    }

    private static JsonNode Screenshot(JsonObject request)
    {
        var element = ResolveTarget(request, out var error) as FrameworkElement;
        if (element is null)
        {
            return error ?? JsonNode.Parse(AgentHost.Error("NOT_VISUAL", "Target is not a FrameworkElement."))!;
        }

        var path = request["file"]?.ToString() ?? Path.Combine(Path.GetTempPath(), $"snoop-agent-{Environment.ProcessId}-{DateTime.Now:HHmmss}.png");
        var dpi = VisualTreeHelper.GetDpi(element);
        var width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX));
        var height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY));
        var bitmap = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        return new JsonObject { ["file"] = path, ["size"] = $"{width}x{height}", ["note"] = "Rendered from the WPF visual tree; HwndHost content (e.g. the classic WebView2 control) is not included; WebView2CompositionControl is." };
    }

    private static JsonNode ExecuteCommand(JsonObject request)
    {
        var element = ResolveTarget(request, out var error);
        if (element is null)
        {
            return error!;
        }

        object? value = (element as FrameworkElement)?.DataContext;
        var path = request["path"]?.ToString() ?? string.Empty;
        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!TryGetMember(value, segment, out value, out var message))
            {
                return JsonNode.Parse(AgentHost.Error("PATH_NOT_FOUND", message))!;
            }
        }

        if (value is not ICommand command)
        {
            return JsonNode.Parse(AgentHost.Error("NOT_A_COMMAND", $"'{path}' is {value?.GetType().FullName ?? "null"}, not an ICommand."))!;
        }

        // "@dc" passes the target's DataContext, e.g. the item view model of a list entry.
        var parameterText = request["parameter"]?.ToString();
        object? parameter = parameterText == "@dc" ? (element as FrameworkElement)?.DataContext : parameterText;
        if (!command.CanExecute(parameter))
        {
            return JsonNode.Parse(AgentHost.Error("CANNOT_EXECUTE", $"'{path}'.CanExecute returned false."))!;
        }

        command.Execute(parameter);
        return new JsonObject { ["result"] = "executed", ["path"] = path };
    }

    private static JsonNode SetProperty(JsonObject request)
    {
        var element = ResolveTarget(request, out var error);
        if (element is null)
        {
            return error!;
        }

        var propertyName = request["property"]?.ToString() ?? string.Empty;
        var descriptor = DependencyPropertyDescriptor.FromName(propertyName, element.GetType(), element.GetType());
        if (descriptor is null)
        {
            return JsonNode.Parse(AgentHost.Error("PROPERTY_NOT_FOUND", $"{element.GetType().Name} has no dependency property '{propertyName}'."))!;
        }

        var text = request["value"]?.ToString();
        var converted = text is null ? null : descriptor.Converter.ConvertFromInvariantString(text);
        element.SetCurrentValue(descriptor.DependencyProperty, converted);

        // Commit the edit like a user would (e.g. TextBox.Text binds with UpdateSourceTrigger=LostFocus).
        BindingOperations.GetBindingExpressionBase(element, descriptor.DependencyProperty)?.UpdateSource();
        return new JsonObject { ["result"] = "set", ["summary"] = Describe(element) };
    }

    private static JsonNode Click(JsonObject request)
    {
        var element = ResolveTarget(request, out var error);
        if (element is null)
        {
            return error!;
        }

        if (element is not ButtonBase button)
        {
            return JsonNode.Parse(AgentHost.Error("NOT_CLICKABLE", $"{element.GetType().Name} is not a ButtonBase."))!;
        }

        if (!button.IsEnabled)
        {
            return JsonNode.Parse(AgentHost.Error("DISABLED", "The button is disabled."))!;
        }

        // ButtonBase.OnClick raises Click and executes Command/CommandParameter, exactly like a real click,
        // without needing input focus or automation peers (Telerik peers may be disabled).
        typeof(ButtonBase).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(button, null);
        return new JsonObject { ["result"] = "clicked", ["summary"] = Describe(element) };
    }

    private static DependencyObject? ResolveTarget(JsonObject request, out JsonNode? error)
    {
        error = null;
        var target = request["target"]?.ToString();
        if (string.IsNullOrEmpty(target))
        {
            var main = Application.Current.MainWindow;
            if (main is null)
            {
                error = JsonNode.Parse(AgentHost.Error("NO_MAIN_WINDOW", "There is no main window; pass target=."));
            }

            return main;
        }

        var matches = Match(target!, ScopeRoots(request)).Take(2).ToList();
        if (matches.Count == 1)
        {
            return matches[0];
        }

        error = JsonNode.Parse(AgentHost.Error(matches.Count == 0 ? "NOT_FOUND" : "AMBIGUOUS", matches.Count == 0 ? $"Nothing matches '{target}'." : $"'{target}' matches several elements; add :nth(n) or use a ref."));
        return null;
    }

    private static IEnumerable<DependencyObject> ScopeRoots(JsonObject request)
    {
        return Application.Current.Windows.Cast<Window>();
    }

    private static IEnumerable<DependencyObject> Match(string selector, IEnumerable<DependencyObject> roots)
    {
        selector = selector.Trim();
        if (RefLookup.TryGetValue(selector, out var reference))
        {
            return reference.TryGetTarget(out var element) ? new[] { element } : Array.Empty<DependencyObject>();
        }

        int? nth = null;
        var nthIndex = selector.LastIndexOf(":nth(", StringComparison.Ordinal);
        if (nthIndex >= 0 && selector.EndsWith(")", StringComparison.Ordinal))
        {
            nth = int.Parse(selector.Substring(nthIndex + 5, selector.Length - nthIndex - 6), System.Globalization.CultureInfo.InvariantCulture);
            selector = selector.Substring(0, nthIndex);
        }

        string? id = null;
        string? typeName = null;
        string? text = null;
        if (selector.StartsWith("#", StringComparison.Ordinal))
        {
            id = selector.Substring(1);
        }
        else
        {
            var quote = selector.IndexOf('"', StringComparison.Ordinal);
            typeName = (quote >= 0 ? selector.Substring(0, quote) : selector).Trim();
            if (quote >= 0)
            {
                text = selector.Substring(quote).Trim().Trim('"');
            }
        }

        var matches = roots.SelectMany(Descendants).Where(element =>
        {
            if (id is not null)
            {
                return element is FrameworkElement frameworkElement
                       && (frameworkElement.Name == id || AutomationProperties.GetAutomationId(frameworkElement) == id);
            }

            if (!string.IsNullOrEmpty(typeName) && !string.Equals(element.GetType().Name, typeName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return text is null || string.Equals(DisplayText(element), text, StringComparison.Ordinal);
        });

        return nth is null ? matches : matches.Skip(nth.Value - 1).Take(1);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            yield return current;
            foreach (var child in Children(current, logical: false))
            {
                queue.Enqueue(child);
            }
        }
    }

    private static IEnumerable<DependencyObject> Children(DependencyObject element, bool logical)
    {
        if (logical)
        {
            return LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>();
        }

        if (element is not Visual and not System.Windows.Media.Media3D.Visual3D)
        {
            return Array.Empty<DependencyObject>();
        }

        var count = VisualTreeHelper.GetChildrenCount(element);
        var children = new List<DependencyObject>(count);
        for (var i = 0; i < count; i++)
        {
            children.Add(VisualTreeHelper.GetChild(element, i));
        }

        // Popups (menus, combo box drop downs) live in their own visual tree.
        if (element is Popup { Child: { } popupChild, IsOpen: true })
        {
            children.Add(popupChild);
        }

        return children;
    }

    private static string Describe(DependencyObject element)
    {
        var text = new StringBuilder(element.GetType().Name).Append(" [").Append(RefOf(element)).Append(']');
        if (element is FrameworkElement frameworkElement)
        {
            if (!string.IsNullOrEmpty(frameworkElement.Name))
            {
                text.Append(" #").Append(frameworkElement.Name);
            }

            var automationId = AutomationProperties.GetAutomationId(frameworkElement);
            if (!string.IsNullOrEmpty(automationId) && automationId != frameworkElement.Name)
            {
                text.Append(" aid=").Append(automationId);
            }
        }

        var display = DisplayText(element);
        if (!string.IsNullOrEmpty(display))
        {
            text.Append(" \"").Append(Truncate(display!, 60)).Append('"');
        }

        if (element is UIElement { IsEnabled: false })
        {
            text.Append(" disabled");
        }

        // Generic flags, so third-party controls (e.g. Telerik RadTreeViewItem) are covered as well.
        foreach (var flag in new[] { "IsChecked", "IsSelected", "IsExpanded" })
        {
            if (element.GetType().GetProperty(flag)?.GetValue(element) is true)
            {
                text.Append(' ').Append(flag.Substring(2).ToUpperInvariant() == "CHECKED" ? "checked" : flag == "IsSelected" ? "selected" : "expanded");
            }
        }

        if (element is FrameworkElement { DataContext: { } dataContext } withContext
            && !ReferenceEquals(dataContext, (VisualTreeHelper.GetParent(withContext) as FrameworkElement)?.DataContext))
        {
            text.Append(" dc=").Append(dataContext.GetType().Name);
        }

        return text.ToString();
    }

    private static string? DisplayText(DependencyObject element)
    {
        switch (element)
        {
            case TextBlock textBlock:
                return textBlock.Text;
            case TextBox textBox:
                return textBox.Text;
            case HeaderedContentControl { Header: string header }:
                return header;
            case HeaderedItemsControl { Header: string itemsHeader }:
                return itemsHeader;
            case ContentControl { Content: string content }:
                return content;
            case FrameworkElement frameworkElement:
                var name = AutomationProperties.GetName(frameworkElement);
                return string.IsNullOrEmpty(name) ? null : name;
            default:
                return null;
        }
    }

    private static string RefOf(DependencyObject element)
    {
        var reference = Refs.GetValue(element, key =>
        {
            var created = "e" + Interlocked.Increment(ref nextRef);
            RefLookup[created] = new WeakReference<DependencyObject>(key);
            return created;
        });
        return reference;
    }

    private static bool IsScalar(object value)
    {
        return value is string || value.GetType().IsPrimitive || value is decimal || value is DateTime || value is DateTimeOffset || value is TimeSpan || value is Guid || value is Enum;
    }

    private static string? Format(object? value)
    {
        return value switch
        {
            null => null,
            string text => Truncate(text, 200),
            _ when IsScalar(value) => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
            _ => "[" + value.GetType().Name + "]"
        };
    }

    private static string? ShortText(object? value)
    {
        if (value is null || IsScalar(value))
        {
            return Format(value);
        }

        var nameProperty = value.GetType().GetProperty("Name") ?? value.GetType().GetProperty("DisplayName") ?? value.GetType().GetProperty("Title");
        var name = nameProperty?.GetValue(value) as string;
        return name is null ? "[" + value.GetType().Name + "]" : $"{name} [{value.GetType().Name}]";
    }

    private static string SafeCanExecute(ICommand command)
    {
        try
        {
            return command.CanExecute(null) ? "true" : "false";
        }
        catch (Exception exception)
        {
            return "error:" + exception.GetType().Name;
        }
    }

    private static string Truncate(string text, int max)
    {
        text = text.Replace('\r', ' ').Replace('\n', ' ');
        return text.Length <= max ? text : text.Substring(0, max) + "...";
    }
}
