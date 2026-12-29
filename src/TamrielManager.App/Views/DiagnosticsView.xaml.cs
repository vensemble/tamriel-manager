using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TamrielManager.App.Controls;
using TamrielManager.Core.Diagnostics;

namespace TamrielManager.App.Views;

public partial class DiagnosticsView : PageBase, IDemo
{
    private bool _loading;
    public DiagnosticsView() { InitializeComponent(); var f = Debounce(Apply); Search.TextChanged += (_, _) => f(); SevF.Changed += Apply; Cat.SelectionChanged += (_, _) => Apply(); Grid1.SelectionChanged += (_, _) => ShowDetail(Grid1.SelectedItem as Diagnostic); Export.Click += (_, _) => Save(); Vm.DiagnosticFilterRequested += c => { _loading = true; Search.Text = ""; SevF.Selected = c switch { "Critical" => 1, "Warning" => 2, _ => 0 }; Cat.SelectedItem = Cat.Items.Contains(c) ? c : "Any category"; _loading = false; Apply(); }; }
    protected override void Refresh() { _loading = true; int N(Severity s) => Vm.AnalysisResult?.Diagnostics.Count(d => d.Severity == s) ?? 0; SevF.Set([("All", Vm.AnalysisResult?.Diagnostics.Count ?? 0, null), ("Serious", N(Severity.Critical), Severity.Critical), ("Attention", N(Severity.Warning), Severity.Warning), ("Info", N(Severity.Info), Severity.Info)]); var k = Cat.SelectedItem as string ?? "Any category"; Cat.Items.Clear(); Cat.Items.Add("Any category"); foreach (var c in Vm.AnalysisResult?.Diagnostics.Select(d => d.Category).Distinct().Order() ?? Enumerable.Empty<string>()) Cat.Items.Add(c); Cat.SelectedItem = Cat.Items.Contains(k) ? k : "Any category"; _loading = false; Apply(); }
    private void Apply() { if (_loading || Grid1 is null) return; var q = Search.Text.Trim(); var l = (Vm.AnalysisResult?.Diagnostics ?? []).Where(d => SevF.Selected switch { 1 => d.Severity == Severity.Critical, 2 => d.Severity == Severity.Warning, 3 => d.Severity == Severity.Info, _ => true }).Where(d => Cat.SelectedIndex <= 0 || d.Category == (string)Cat.SelectedItem).Where(d => q.Length == 0 || Has(d.Title, q) || Has(d.Subject, q) || Has(d.Explanation, q)).ToList(); Grid1.ItemsSource = l; Count.Text = Vm.AnalysisResult is null ? "No analysis yet" : $"{l.Count:N0} findings"; if (l.Count > 0) Grid1.SelectedIndex = 0; else ShowDetail(null); Export.IsEnabled = Vm.AnalysisResult is not null; }
    private void ShowDetail(Diagnostic? d)
    {
        Detail.Children.Clear(); if (d is null) { Detail.Children.Add(Text(Vm.AnalysisResult is null ? "Run an analysis to check your setup." : "Nothing to show with these filters.", "Dim")); return; } Detail.Children.Add(Text(d.Title, "H2")); var s = SevLine(d.Severity, Sev.Text(d.Severity)); s.Margin = new(0, 4, 0, 12); Detail.Children.Add(s); Detail.Children.Add(Text(d.Explanation)); Detail.Children.Add(Text("What you can do", "H2", new(0, 16, 0, 6))); Detail.Children.Add(Text(d.Recommendation)); var w = new WrapPanel { Margin = new(0, 14, 0, 0) }; void B(string t, Action a) { var b = new Button { Content = t, Margin = new(0, 0, 8, 6) }; b.Click += (_, _) => a(); w.Children.Add(b); }
        if (d.Category == "Record conflict" && d.Plugin is not null) B("Show records", () => Vm.ShowConflicts("Records:plugin=" + d.Plugin)); if (d.Category == "Overwrite" && d.Mod is not null) B("Show files", () => Vm.ShowConflicts("Files:mod=" + d.Mod.Name)); if (d.Category is "Load order" or "Missing requirement" && d.Plugin is not null) B("Open Plugin Manager", () => Vm.Page = ViewModels.Page.Plugins); if (d.Mod is { Kind: ModKind.Managed }) B("Open mod folder", () => OpenFolder(d.Mod.RootPath)); if (w.Children.Count > 0) Detail.Children.Add(w);
        if (d.Details is { Count: > 0 }) { Detail.Children.Add(Text("Affected items", "H2", new(0, 14, 0, 6))); Detail.Children.Add(new TextBox { Text = string.Join("\n", d.Details), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 12, VerticalContentAlignment = VerticalAlignment.Top }); }
    }
    private void Save()
    {
        var d = new SaveFileDialog { FileName = $"skyrim-report-{DateTime.Now:yyyy-MM-dd}.txt", Filter = "Text file|*.txt" }; if (d.ShowDialog() != true) return; var s = Vm.Session!; var a = Vm.AnalysisResult!; var b = new StringBuilder($"Tamriel Manager report, {DateTime.Now:g}\n{s.Game.EditionText}\n{s.Workspace.Title}, profile {s.Workspace.ActiveProfile}\n\nPLUGINS\n"); foreach (var p in s.Plugins) b.AppendLine($"{p.IndexText,-7} {(p.Active ? "*" : " ")} {p.Name}"); b.AppendLine("\nMODS (lowest priority first)"); foreach (var m in s.Mods.Where(m => m.IsMod)) b.AppendLine($"{(m.Enabled ? "+" : "-")} {m.Name}"); b.AppendLine("\nFINDINGS"); foreach (var x in a.Diagnostics) { b.AppendLine($"[{x.Severity}] {x.Subject}: {x.Title}\n    {x.Explanation}\n    {x.Recommendation}"); foreach (var i in x.Details?.Take(30) ?? []) b.AppendLine("      " + i); }
        try { File.WriteAllText(d.FileName, b.ToString()); Vm.Status = "Report saved"; } catch (IOException e) { Dialogs.Error("The report was not saved", e.Message); }
    }
    public IReadOnlyList<string> DemoStates => ["All"]; public Task ShowDemo(string n) { SevF.Selected = 0; Cat.SelectedIndex = 0; return Task.CompletedTask; }
}
