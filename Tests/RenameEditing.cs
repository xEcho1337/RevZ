using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using AvaloniaEdit;
using RevZ.Core.AST;
using RevZ.Core.Decompilation;
using RevZ.Rename;
using RevZ.Views.Panels;

namespace RevZ.RegressionTests;

internal static class RenameEditing
{
    public static void Run(Action<string, Action> test, Action<bool, string> assert)
    {
        foreach (var type in new[] { "unknown8_t", "unknown16_t", "unknown32_t", "unknown64_t", "int32_t", "uint64_t", "_unknown64" })
        {
            test($"Generated type {type} cannot be a rename target", () =>
            {
                assert(CIdentifierScanner.IsReserved(type), "A generated type was treated as a variable.");
                assert(CIdentifierScanner.Resolve($"{type} call;", 0) == null, "The type became a rename target.");
            });
        }

        test("Rename resolves declarations and uses after a generated return type", () =>
        {
            const string text = "unknown64_t _start() { int32_t call = main(); __syscall(0x3C, call); }";
            foreach (var start in new[] { text.IndexOf("call", StringComparison.Ordinal), text.LastIndexOf("call", StringComparison.Ordinal) })
                for (var position = start; position <= start + 4; position++)
                {
                    var target = CIdentifierScanner.Resolve(text, position);
                    assert(target is { Name: "call", IsFunction: false, Occurrences.Count: 2 },
                        $"Offset {position} selected {target?.Name} instead of call.");
                }
        });

        AppBuilder.Configure<App>().UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        foreach (var keyboard in new[] { false, true })
            foreach (var reattach in new[] { false, true })
            {
                test($"Editor rename selects the current variable and persists it (F2={keyboard}, reattach={reattach})", () =>
                {
                    var decompiler = CallResultTypes.Create(DecompilationMode.All);
                    var view = new DecompilerView();
                    var window = new Window { Content = view, Width = 900, Height = 500 };
                    window.Show();
                    try
                    {
                        view.SetDecompiler(decompiler);
                        var editor = view.FindControl<TextEditor>("DecompilerEditor")!;
                        PumpUntil(() => editor.Text.Contains("int32_t call"));
                        if (reattach)
                        {
                            window.Content = null;
                            window.Content = view;
                        }

                        editor.TextArea.Focus();
                        editor.CaretOffset = editor.Text.LastIndexOf("call", StringComparison.Ordinal);
                        if (keyboard)
                        {
                            window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.None, null);
                            window.KeyRelease(Key.F2, RawInputModifiers.None, PhysicalKey.None, null);
                        }
                        else
                            view.BeginRename();

                        assert(editor.SelectedText == "call", $"Selected '{editor.SelectedText}' instead of the current variable.");
                        window.KeyTextInput("exit_status");
                        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
                        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
                        PumpUntil(() => SymbolRenamer.IsRenameable(decompiler.Ast.GetFunctionNode("_start")!, "exit_status"));
                        assert(editor.Text.Contains("int32_t exit_status = main();")
                            && editor.Text.Contains("__syscall(0x3C, exit_status);")
                            && editor.Text.StartsWith("unknown64_t _start()", StringComparison.Ordinal),
                            "Rename did not update both occurrences or changed the return type.");
                    }
                    finally
                    {
                        window.Close();
                    }
                });
            }
    }

    private static void PumpUntil(Func<bool> ready)
    {
        var timer = Stopwatch.StartNew();
        while (!ready())
        {
            Dispatcher.UIThread.RunJobs();
            if (timer.Elapsed > TimeSpan.FromSeconds(5))
                throw new InvalidOperationException("The editor did not complete the rename operation.");
            Thread.Sleep(1);
        }
        Dispatcher.UIThread.RunJobs();
    }
}
