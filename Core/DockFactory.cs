using System;
using System.Collections.Generic;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;
using Revbrrr.ViewModels;
using Revbrrr.ViewModels.Panels;

namespace Revbrrr.Core;

public class DockFactory(ReversingViewModel context) : Factory
{
    private ControlFlowGraphToolViewModel? _cfgTool;

    public override IRootDock CreateLayout()
    {
        var functionsTool = new FunctionsToolViewModel();
        var sectionsTool = new SectionsToolViewModel();
        var disasmTool = new DisassemblyToolViewModel();
        var decompTool = new DecompilerToolViewModel();
        var cfgTool = new ControlFlowGraphToolViewModel();

        context.ControlFlowGraphTool = cfgTool;
        _cfgTool = cfgTool;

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

        var functionsDock = CreateToolDock(functionsTool, 0.55);
        var sectionsDock = CreateToolDock(sectionsTool, 0.45);
        var disasmDock = CreateToolDock(disasmTool, 0.4);
        var decompDock = CreateToolDock(decompTool, 0.4);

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

        // default dock layout
        var mainLayout = new ProportionalDock
        {
            Orientation = Orientation.Horizontal,
            VisibleDockables = CreateList<IDockable>(
                leftSidebar,
                splitter1,
                disasmDock,
                splitter2,
                decompDock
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
            [ "ControlFlowGraph" ] = () => _cfgTool ?? (object)context,
        }!;
        
        base.InitLayout(layout);
    }
}
