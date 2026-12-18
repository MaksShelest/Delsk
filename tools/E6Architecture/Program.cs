using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// Срез берём из объектов Git. Изменения рабочей копии не попадают в оценку.
const string commit = "071953af76c1c8d540c96cfa1a0f0615818d1134";
if (args.Length != 1) throw new ArgumentException("Укажите файл отчёта.");
var paths = Encoding.UTF8.GetString(Git("ls-tree", "-r", "-z", "--name-only", commit).ToArray())
    .Split('\0', StringSplitOptions.RemoveEmptyEntries);
string[] roots = ["src", "tests", "scripts", "tools", "art", "ResearchLab.sh", "ResearchLab.cmd"];
string[] extensions = [".cs", ".py", ".gd", ".js", ".css", ".html", ".ps1", ".cmd", ".sh"];
var target = paths.Where(p => roots.Contains(p.Split('/')[0]) && extensions.Contains(Path.GetExtension(p)))
    .ToHashSet(StringComparer.Ordinal);
using var archive = new ZipArchive(Git(["archive", "--format=zip", commit, "--", ..roots]));
var files = new List<Source>();
var parts = new List<Part>();
var methods = new List<Method>();
var markers = new List<string>();
var parse = new CSharpParseOptions(LanguageVersion.CSharp14);
foreach (var entry in archive.Entries)
{
    string path = entry.FullName;
    if (!target.Remove(path)) continue;
    using var reader = new StreamReader(entry.Open(), new UTF8Encoding(false, true));
    string content = reader.ReadToEnd();
    string[] components = path.Split('/');
    string module = components[0] switch
    {
        "src" or "tests" => components[0] + "/" + components[1],
        "scripts" when components[1].StartsWith("research_", StringComparison.Ordinal) => "scripts/research_*",
        "scripts" => "scripts/other",
        "tools" or "art" => components[0],
        _ => "launch"
    };
    int lines = content.Count(c => c == '\n') + (content.Length > 0 && !content.EndsWith('\n') ? 1 : 0);
    files.Add(new(path, module, Path.GetExtension(path), lines));
    if (Regex.IsMatch(content, @"\b(TODO|FIXME)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        markers.Add(path);
    if (!path.EndsWith(".cs", StringComparison.Ordinal)) continue;
    var tree = CSharpSyntaxTree.ParseText(content, parse, path);
    if (tree.GetDiagnostics().FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error) is {} error)
        throw new InvalidDataException(error.ToString());

    foreach (var type in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
    {
        var name = string.Join(".", type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString())
            .Concat(type.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().Reverse().Select(t => t.Identifier.Text + (t.Arity > 0 ? "`"+ t.Arity : ""))));
        var fields = type.Members.OfType<FieldDeclarationSyntax>().SelectMany(f => f.Declaration.Variables)
            .Select(v => v.Identifier.Text).ToHashSet();
        var tokens = type.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.Text).ToHashSet();
        parts.Add(new(name, module, path, Size(type), type.Modifiers.Any(SyntaxKind.PartialKeyword), fields, tokens));
        foreach (var m in type.Members.OfType<MethodDeclarationSyntax>())
        {
            // Считаем конструкции в поддереве, включая вложенные функции. Это не число независимых путей.
            int branches = m.DescendantNodes().Count(n => n is IfStatementSyntax or ConditionalExpressionSyntax
                or SwitchSectionSyntax or SwitchExpressionArmSyntax or CatchClauseSyntax or ForStatementSyntax
                or CommonForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax);
            var body = ((SyntaxNode?)m.Body ?? m.ExpressionBody)?.DescendantTokens().Select(t => t.Text).ToArray() ?? [];
            bool xunit = m.AttributeLists.SelectMany(l => l.Attributes).Any(a => a.Name.ToString() is "Theory" or "Fact");
            methods.Add(new(name, m.Identifier.Text, path, Line(m), Size(m), branches, body.Length, xunit,
                body.Length >= 80 ? string.Join("\0", body) : null));
        }
    }
}
if (target.Count != 0) throw new Exception("Пропущены файлы из Git.");
var product = methods.Where(m => m.Path.StartsWith("src/", StringComparison.Ordinal)).ToArray();
var report = new
{
    commit, compiler = typeof(CSharpSyntaxTree).Assembly.GetName().Version!.ToString(),
    tree = paths.Length, docs = Count("docs/"), verification = Count("docs/verification/"),
    rootDocs = paths.Count(p => p.StartsWith("docs/", StringComparison.Ordinal) && p.Count(c => c == '/') == 1),
    reports = Count("docs/IMPLEMENTATION_REPORT_"), worklogs = Count("docs/WORKLOG_"),
    clientRoot = paths.Count(p => p.StartsWith("src/Client.Godot/", StringComparison.Ordinal) && p.Count(c => c == '/') == 2),
    allSources = files.Count, lines = files.Sum(f => f.Lines), markers,
    modules = files.GroupBy(f => f.Module).OrderBy(g => g.Key, StringComparer.Ordinal)
        .Select(g => new { module = g.Key, files = g.Count(), lines = g.Sum(f => f.Lines),
            flat = g.Count(f => f.Path.Count(c => c == '/') == (g.Key.Split('/')[0] is "src" or "tests" ? 2 : 1)),
            extensions = g.GroupBy(f => f.Extension).ToDictionary(h => h.Key, h => h.Count()) }),
    files = files.OrderByDescending(f => f.Lines).Take(20).Select(f => new { f.Path, f.Lines }),
    types = parts.Where(p => p.Module.StartsWith("src/", StringComparison.Ordinal)).GroupBy(p => (p.Module,p.Type))
        .OrderByDescending(g => g.Sum(p => p.Lines)).Take(15).Select(g => new {
            g.Key.Module, g.Key.Type, parts = g.Count(), partialParts = g.Count(p => p.Partial),
            files = g.Select(p => p.Path).Distinct().Count(), lines = g.Sum(p => p.Lines),
            methods = product.Count(m => m.Type == g.Key.Type && g.Any(p => p.Path == m.Path)),
            fields = g.SelectMany(p => p.Fields).Distinct().Count(),
            reach = g.SelectMany(p => p.Fields).Distinct().Select(field => new { field, files = g.Count(p => p.Identifiers.Contains(field)) })
                .OrderByDescending(p => p.files).ThenBy(p => p.field, StringComparer.Ordinal).Take(5)
        }),
    longest = product.OrderByDescending(m => m.Lines).Take(12).Select(Describe),
    mostBranches = product.OrderByDescending(m => m.Branches).Take(12).Select(Describe),
    duplicates = product.Where(m => m.Body != null).GroupBy(m => m.Body).Where(g => g.Count() > 1)
        .OrderByDescending(g => g.First().Tokens).Select(g => g.Select(Describe)),
    testMethods = methods.Count(m => m.Test && m.Path.StartsWith("tests/Simulation.Tests/", StringComparison.Ordinal))
};
File.WriteAllText(args[0], JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n");

int Count(string prefix) => paths.Count(p => p.StartsWith(prefix, StringComparison.Ordinal));
static object Describe(Method m) => new { m.Path, m.Name, m.Start, m.Lines, m.Branches, m.Tokens };
static int Line(SyntaxNode n) => n.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
static int Size(SyntaxNode n) => n.GetLocation().GetLineSpan().EndLinePosition.Line + 2 - Line(n);
static MemoryStream Git(params string[] args)
{
    var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true };
    foreach (string arg in args) info.ArgumentList.Add(arg);
    using var child = Process.Start(info) ?? throw new Exception("Не найден Git");
    var bytes = new MemoryStream();
    child.StandardOutput.BaseStream.CopyTo(bytes);
    child.WaitForExit();
    if (child.ExitCode != 0) throw new Exception("Проверьте наличие ревизии и корневой каталог.");
    bytes.Position = 0;
    return bytes;
}
record Source(string Path, string Module, string Extension, int Lines);
record Part(string Type, string Module, string Path, int Lines, bool Partial, HashSet<string> Fields, HashSet<string> Identifiers);
record Method(string Type, string Name, string Path, int Start, int Lines, int Branches, int Tokens, bool Test, string? Body);
