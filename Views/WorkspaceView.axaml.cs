using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia.Controls;
using Revbro.Core;
using Revbro.Core.AST;
using Revbro.Core.Decompilation;
using Revbro.Core.Elf;
using Revbro.Core.Elf.Section;
using Revbro.Core.Utils;

namespace Revbro.Views;

public record FunctionItem(string Name, ulong Address);

public enum NodeKind
{
    Challenge,
    Section,
    Function
}

public sealed class TreeNode
{
    public required string Name { get; init; }
    public required NodeKind Kind { get; init; }

    public string IconPath =>
        Kind switch
        {
            NodeKind.Challenge => "/Assets/Icons/google/code.svg",
            NodeKind.Section => "/Assets/Icons/google/folder.svg",
            NodeKind.Function => "/Assets/Icons/google/braces.svg",
            _ => "/Assets/Icons/google/help.svg"
        };
    
    public ObservableCollection<TreeNode> Children { get; } = new();
    public object? Payload { get; init; }
}

public partial class WorkspaceView : UserControl
{
    private Decompiler? _decompiler;

    public ObservableCollection<TreeNode> Nodes = [];

    public WorkspaceView()
    {
        InitializeComponent();
    }

    public void SetDecompiler(Decompiler decompiler)
    {
        FunctionsTree.ItemsSource = new List<TreeNode>();
        _decompiler = decompiler;

        var rootNode = new TreeNode
        {
            Name = Path.GetFileNameWithoutExtension(decompiler.File.Path),
            Kind = NodeKind.Challenge,
        };
        var sections = decompiler.File.Sections;

        for (var i = 0; i < sections.Count; i++)
        {
            var section = sections[i];
            if (section.Header.Size == 0)
                continue;

            var sectionNode = new TreeNode
            {
                Name = section.Name,
                Kind = NodeKind.Section
            };
            
            var sectionFuncs = decompiler.Asm
                .Select(k => k.Key)
                .Where(k => k.SectionIndex == i)
                .ToList();

            foreach (var function in sectionFuncs)
            {
                var funcNode = new TreeNode
                {
                    Name = function.Name,
                    Kind = NodeKind.Function,
                    Payload = new FunctionItem(function.Name, function.Address)
                };
                
                sectionNode.Children.Add(funcNode);
            }
            
            if (sectionFuncs.Count > 0)
                rootNode.Children.Add(sectionNode);
        }
        
        Nodes.Add(rootNode);
        FunctionsTree.ItemsSource = Nodes;
        
        PopulateDisassembly(decompiler);
    }

    private void FunctionSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_decompiler is null)
            return;

        if (FunctionsTree.SelectedItem is not TreeNode node)
            return;

        if (node.Kind != NodeKind.Function)
            return;

        if (node.Payload is FunctionItem item)
            DisassemblyView.ScrollToFunction(item.Name);
    }

    private void PopulateDisassembly(Decompiler decompiler)
    {
        var displayList = new List<DisassemblyEntry>();

        var sections = decompiler.File.Sections;

        for (var i = 0; i < sections.Count; i++)
        {
            var section = sections[i];
            if (section.Header.Size == 0)
                continue;

            var isExec = (section.Header.Flags & 0x4) != 0;
            if (isExec)
            {
                displayList.Add(new CommentEntry
                {
                    Address = section.Header.Address - 1,
                    Value = section.Name
                });

                foreach (var (func, instructions) in decompiler.Asm)
                {
                    if (func.SectionIndex != i)
                        continue;

                    displayList.AddRange(
                        instructions.Select(ins => new InstructionEntry
                        {
                            Address = ins.Address,
                            Instruction = ins
                        })
                    );
                }
            }
            else
            {
                if (section.Header.Address == 0 || section.Data.Length == 0)
                    continue;

                var commentAddress = section.Header.Address > 0
                    ? section.Header.Address - 1
                    : section.Header.Address;

                displayList.Add(new CommentEntry
                {
                    Address = commentAddress,
                    Value = $"{section.Name} (data)"
                });

                displayList.AddRange(BuildDataEntries(section));
            }
        }

        foreach (var func in decompiler.File.GetFunctions())
        {
            displayList.Add(new FunctionEntry
            {
                Address = func.Address,
                Name = func.Name
            });
        }

        var sortedList = displayList
            .OrderBy(e => e.Address)
            .ThenBy(e => e is FunctionEntry ? 0 : 1)
            .ToList();

        DisassemblyView.SetItems(sortedList);
    }

    private static IEnumerable<DataEntry> BuildDataEntries(ElfSection section)
    {
        var data = section.Data;
        var baseAddress = section.Header.Address;
        var offset = 0;

        while (offset < data.Length)
        {
            if (BinaryUtils.TryReadString(data, (uint)offset, out var text) && text.Length > 0)
            {
                var consumed = text.Length + 1;
                var escaped = TextEscaper.StringLiteral(text);

                yield return new DataEntry
                {
                    Address = baseAddress + (ulong)offset,
                    Text = $".string \"{escaped}\"",
                    IsString = true
                };

                offset += consumed;
                continue;
            }

            var count = Math.Min(16, data.Length - offset);
            var bytes = new StringBuilder();

            for (var i = 0; i < count; i++)
            {
                if (i > 0) bytes.Append(", ");
                bytes.Append($"0x{data[offset + i]:X2}");
            }

            yield return new DataEntry
            {
                Address = baseAddress + (ulong)offset,
                Text = $".byte {bytes}",
                IsString = false
            };

            offset += count;
        }
    }
}
