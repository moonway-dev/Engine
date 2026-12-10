using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Avalonia.Controls;

namespace Engine.Editor.Build;

internal static class NativeAotUiDocuments
{
    private static readonly Regex Includes = new(@"<\?include\s+([^?\s]+)\s*\?>", RegexOptions.CultureInvariant);
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    internal static int Generate(IReadOnlyDictionary<string, byte[]> entries, string generatedRoot)
    {
        Dictionary<string, string> sources = entries.Where(pair => pair.Key.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(pair => pair.Key, pair => Encoding.UTF8.GetString(pair.Value).TrimStart('\uFEFF'), StringComparer.OrdinalIgnoreCase);
        HashSet<string> included = new(sources.Values.SelectMany(source => Includes.Matches(source).Select(match => match.Groups[1].Value)), StringComparer.OrdinalIgnoreCase);
        StringBuilder types = new("namespace EngineGenerated;\n\n");
        StringBuilder registrations = new();
        string uiRoot = Path.Combine(generatedRoot, "Ui");
        int count = 0;
        foreach (string path in sources.Keys.Order(StringComparer.OrdinalIgnoreCase))
        {
            if (included.Contains(path) && !sources[path].Contains(Avalonia.NamespaceName, StringComparison.Ordinal))
                continue;
            string text = Expand(path, sources, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            XElement root;
            try
            {
                root = XDocument.Parse(text, LoadOptions.PreserveWhitespace).Root ?? throw new XmlException("Document has no root element.");
            }
            catch (XmlException exception)
            {
                throw new InvalidDataException($"UI document '{path}': {exception.Message}", exception);
            }
            Type? rootType = root.Name.Namespace == Avalonia
                ? typeof(Control).Assembly.GetType($"Avalonia.Controls.{root.Name.LocalName}") : null;
            if (rootType is null || rootType.IsSealed || !typeof(Control).IsAssignableFrom(rootType))
            {
                root = new XElement(Avalonia + "UserControl", root);
                rootType = typeof(UserControl);
            }
            string type = $"PlayerUi{count++}";
            root.SetAttributeValue(XNamespace.Xmlns + "x", Xaml.NamespaceName);
            root.SetAttributeValue(Xaml + "Class", $"EngineGenerated.{type}");
            root.SetAttributeValue(Xaml + "CompileBindings", "False");
            Directory.CreateDirectory(uiRoot);
            File.WriteAllText(Path.Combine(uiRoot, $"{type}.xaml"), root.ToString(SaveOptions.DisableFormatting));
            types.AppendLine($"internal sealed partial class {type} : global::{rootType.FullName}")
                .AppendLine("{").AppendLine($"    public {type}() => global::Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);")
                .AppendLine("}").AppendLine();
            registrations.AppendLine($"        global::Engine.UI.CompiledUiDocuments.Register({JsonSerializer.Serialize(path)}, static () => new {type}());");
        }
        if (count == 0)
            return 0;
        types.AppendLine("internal static class PlayerUiRegistration")
            .AppendLine("{")
            .AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]")
            .AppendLine("    internal static void Register()")
            .AppendLine("    {").Append(registrations).AppendLine("    }").AppendLine("}");
        File.WriteAllText(Path.Combine(generatedRoot, "GameUi.g.cs"), types.ToString());
        return count;
    }

    private static string Expand(string path, Dictionary<string, string> sources, HashSet<string> stack)
    {
        if (!stack.Add(path))
            throw new InvalidDataException($"Circular UI include: '{path}'.");
        if (!sources.TryGetValue(path, out string? source))
            throw new InvalidDataException($"UI include '{path}' was not bundled.");
        string expanded = Includes.Replace(source, match => Expand(match.Groups[1].Value, sources, stack));
        stack.Remove(path);
        return expanded;
    }
}
