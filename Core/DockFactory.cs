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
    public override IRootDock CreateLayout()
    {
        var functionsTool = new FunctionsToolViewModel();
        var disasmTool = new DisassemblyToolViewModel();
        var decompTool = new DecompilerToolViewModel();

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

        var functionsDock = CreateToolDock(functionsTool, 0.2);
        var disasmDock = CreateToolDock(disasmTool, 0.4);
        var decompDock = CreateToolDock(decompTool, 0.4);
        var splitter1 = new ProportionalDockSplitter();
        var splitter2 = new ProportionalDockSplitter();

        // default dock layout
        var mainLayout = new ProportionalDock
        {
            Orientation = Orientation.Horizontal,
            VisibleDockables = CreateList<IDockable>(
                functionsDock,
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
            [ "Disassembly" ] = () => context,
            [ "Decompiler" ] = () => context,
        }!;
        
        base.InitLayout(layout);
    }
}
