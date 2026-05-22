using System;
using System.Collections.Generic;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using Revbro.ViewModels;
using Revbro.ViewModels.Panels;
using Revbro.ViewModels.Panels.Chat;

namespace Revbro.Core;

public class DockFactory(ReversingViewModel context) : Factory
{
    public Tool FunctionsTool;
    public Tool SectionsTool;
    public Tool DisasmTool;
    public Tool DecompTool;
    public Tool ChatTool;
    
    public override IRootDock CreateLayout()
    {
        FunctionsTool = new FunctionsToolViewModel();
        SectionsTool = new SectionsToolViewModel();
        DisasmTool = new DisassemblyToolViewModel();
        DecompTool = new DecompilerToolViewModel();
        ChatTool = new ChatToolViewModel(context.LlmClient);
        
        ToolDock CreateToolDock(Tool tool, double proportion)
        {
            return new ToolDock
            {
                Proportion = proportion,
                VisibleDockables = CreateList<IDockable>(tool),
                ActiveDockable = tool,
                DefaultDockable = tool
            };
        }

        var functionsDock = CreateToolDock(FunctionsTool, 0.55);
        var sectionsDock = CreateToolDock(SectionsTool, 0.45);
        var disasmDock = CreateToolDock(DisasmTool, 0.4);
        var decompDock = CreateToolDock(DecompTool, 0.4);
        var chatDock = CreateToolDock(ChatTool, 0.5);

        var splitter0 = new ProportionalDockSplitter();
        var splitter1 = new ProportionalDockSplitter();
        var splitter2 = new ProportionalDockSplitter();
        var splitter3 = new ProportionalDockSplitter();

        var leftSidebar = new ProportionalDock
        {
            Orientation = Orientation.Vertical,
            VisibleDockables = CreateList<IDockable>(
                functionsDock,
                splitter0,
                sectionsDock
            ),
            ActiveDockable = functionsDock,
            DefaultDockable = functionsDock
        };

        var rightSidebar = new ProportionalDock
        {
            Orientation = Orientation.Vertical,
            // Keep chat dock present but closed by default so ToggleChatDock can open it
            VisibleDockables = CreateList<IDockable>(
                chatDock
            ),
            ActiveDockable = chatDock,
            DefaultDockable = chatDock
        };

        // default dock layout
        var mainLayout = new ProportionalDock
        {
            Orientation = Orientation.Horizontal,
            VisibleDockables = CreateList<IDockable>(
                leftSidebar,
                splitter1,
                disasmDock,
                splitter2,
                decompDock,
                splitter3,
                rightSidebar
            ),
            ActiveDockable = functionsDock,
            DefaultDockable = functionsDock
        };

        var root = CreateRootDock();
        root.Id = "Root";
        root.VisibleDockables = CreateList<IDockable>(mainLayout);
        root.ActiveDockable = mainLayout;
        root.DefaultDockable = mainLayout;
        return root;
    }

    public override void InitLayout(IDockable layout)
    {
        ContextLocator = new Dictionary<string, Func<object>>
        {
            [ "Functions" ] = () => context,
            [ "Sections" ] = () => context,
            [ "Disassembly" ] = () => context,
            [ "Decompiler" ] = () => context,
            [ "Chat" ] = () => context
        }!;
        
        base.InitLayout(layout);
    }
}
