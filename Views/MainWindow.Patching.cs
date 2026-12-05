using System;
using System.IO;
using System.Collections.Generic;
using RevZ.Core.Decompilation;
using System.Linq;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using RevZ.Core.Patching;
using RevZ.Core;

namespace RevZ.Views;

public partial class MainWindow
{
    private TaskCompletionSource<byte[]?>? _patchCompletion;
    private PatchInstructionView? _patchView;
    private IInputElement? _focusBeforePatch;
    private BinaryPatchSession? _patchSession;
    private bool _isExportingBinary;
    private TaskCompletionSource<PendingPatchChoice>? _leaveCompletion;
    private bool _confirmingClose;
    private bool _allowCloseWithPatches;

    public bool HasUnexportedPatches => _patchSession?.HasUnexportedChanges == true;
    public bool CanExportBinary => _patchSession is not null && !IsWorkspaceLoading && !_isExportingBinary && !_isPatchingInstruction;
    public string PendingPatchesLabel => _patchSession?.PendingPatchCount == 1
        ? "1 unexported patch" : $"{_patchSession?.PendingPatchCount ?? 0} unexported patches";

    private void NotifyPatchState()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasUnexportedPatches)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanExportBinary)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PendingPatchesLabel)));

        if (_decompiler is not null)
            TitleBarText = $"RevZ — {_decompiler.File.Path}{(HasUnexportedPatches ? " *" : "")}";
    }

    public bool IsPatchOpen
    {
        get;
        private set
        {
            if (field == value)
                return;

            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPatchOpen)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsModalOpen)));
        }
    }

    private Task<byte[]?> ShowPatchEditorAsync(InstructionPatcher patcher)
    {
        _focusBeforePatch = FocusManager?.GetFocusedElement();
        _patchCompletion = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _patchView = new PatchInstructionView(patcher);
        _patchView.CancelRequested += (_, _) => ClosePatchEditor();
        _patchView.ApplyRequested += (_, args) => ClosePatchEditor(args.Bytes);
        PatchContent.Content = _patchView;
        IsPatchOpen = true;
        Dispatcher.UIThread.Post(() => _patchView?.FocusInput(), DispatcherPriority.Loaded);
        return _patchCompletion.Task;
    }

    private void ClosePatchEditor(byte[]? bytes = null)
    {
        if (_leaveCompletion is not null)
        {
            FinishLeavePrompt(PendingPatchChoice.Cancel);
            return;
        }

        if (_patchCompletion is not { } completion)
            return;

        _patchCompletion = null;
        _patchView = null;
        PatchContent.Content = null;
        IsPatchOpen = false;
        _focusBeforePatch?.Focus();
        _focusBeforePatch = null;
        completion.TrySetResult(bytes);
    }

    private void DismissPatchBackdrop(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ClosePatchEditor();
            e.Handled = true;
        }
    }

    private void PatchOverlay_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ClosePatchEditor();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _patchView?.FindControl<Button>("ApplyPatchButton") is { IsEnabled: true } button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            e.Handled = true;
        }
    }

    private void OnRevbroInstructionsPatched(Decompiler decompiler, BinaryPatchSession session, IReadOnlyList<string> names)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_decompiler, decompiler) || !ReferenceEquals(_patchSession, session))
                return;

            RefreshPatchedWorkspace(decompiler, session, names);
            NotifyPatchState();
        });
    }

    private void RefreshPatchedWorkspace(Decompiler decompiler, BinaryPatchSession session, IReadOnlyList<string> names)
    {
        _hexDocument = session.Document;
        var instructions = decompiler.Asm.Where(pair => names.Contains(pair.Key.Name))
            .SelectMany(pair => pair.Value).ToArray();
        var replacements = instructions.GroupBy(instruction => instruction.Address)
            .ToDictionary(group => group.Key, group => group.First());
        _disassemblyItems = _disassemblyItems?.Select(entry =>
            entry is InstructionEntry old && replacements.TryGetValue(old.Address, out var instruction)
                ? new InstructionEntry
                {
                    Address = old.Address,
                    Instruction = instruction,
                    Comment = instruction.Comment ?? string.Empty
                }
                : entry).ToArray();
        foreach (var pane in _workspacePanes)
            pane.RefreshPatchedFunctions(names, instructions, session.Document);
    }

    private async void WorkspacePane_InstructionPatchRequested(object? sender, InstructionPatchRequestedEventArgs args)
    {
        if (_isPatchingInstruction || IsWorkspaceLoading || IsModalOpen
            || _isExportingBinary || _decompiler is not { } decompiler || _patchSession is not { } session)
            return;

        _isPatchingInstruction = true;
        NotifyPatchState();

        try
        {
            var patcher = new InstructionPatcher(decompiler.File, session.Document.Data, args.Instruction);
            var bytes = await ShowPatchEditorAsync(patcher);

            if (bytes is null)
                return;

            IsWorkspaceLoading = true;
            var prepared = await Task.Run(() => session.Prepare(patcher.Address, bytes));

            if (!ReferenceEquals(_patchSession, session))
                return;

            var names = session.Commit(prepared);
            RefreshPatchedWorkspace(decompiler, session, names);
        }
        catch (Exception exception)
        {
            await new ErrorDialogWindow("Unable to patch instruction", exception.Message).ShowDialog(this);
        }
        finally
        {
            _isPatchingInstruction = false;
            IsWorkspaceLoading = false;
            NotifyPatchState();
        }
    }

    private async void ExportBinary_OnClick(object? sender, EventArgs args) => await ExportBinaryAsync();

    private void FallbackExportBinary_OnClick(object? sender, RoutedEventArgs args) => ExportBinary_OnClick(sender, args);

    private async Task<bool> ExportBinaryAsync(bool allowModal = false)
    {
        if (!CanExportBinary || (IsModalOpen && !allowModal)
            || _patchSession is not { } session || _decompiler is not { } decompiler)
            return false;

        _isExportingBinary = true;
        NotifyPatchState();

        try
        {
            var output = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export binary",
                SuggestedFileName = Path.GetFileName(decompiler.File.Path) + ".patched",
                FileTypeChoices = [new FilePickerFileType("ELF binary") { Patterns = ["*"] }],
                ShowOverwritePrompt = true
            });

            if (output is null)
                return false;

            var path = output.TryGetLocalPath() ?? throw new IOException("Choose a local destination for the ELF.");
            var snapshot = session.Document.Data.ToArray();
            await InstructionPatcher.SaveAsync(path, snapshot, decompiler.File.Path);

            if (ReferenceEquals(_patchSession, session))
                session.MarkExported(snapshot);

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await new ErrorDialogWindow("Unable to export binary", exception.Message).ShowDialog(this);
            return false;
        }
        finally
        {
            _isExportingBinary = false;
            NotifyPatchState();
        }
    }

    private async Task<bool> TryLeaveWorkspaceAsync()
    {
        if (!HasUnexportedPatches)
            return true;

        if (_leaveCompletion is not null)
            return false;

        ClosePatchEditor();
        _focusBeforePatch = FocusManager?.GetFocusedElement();
        _leaveCompletion = new TaskCompletionSource<PendingPatchChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompt = new PendingPatchesView();
        prompt.ChoiceRequested += (_, args) => FinishLeavePrompt(args.Choice);
        PatchContent.Content = prompt;
        IsPatchOpen = true;
        Dispatcher.UIThread.Post(prompt.FocusInitialControl, DispatcherPriority.Loaded);
        var choice = await _leaveCompletion.Task;
        return choice == PendingPatchChoice.Discard
            || (choice == PendingPatchChoice.Export && await ExportBinaryAsync(allowModal: true));
    }

    private void FinishLeavePrompt(PendingPatchChoice choice)
    {
        if (_leaveCompletion is not { } completion)
            return;

        _leaveCompletion = null;
        PatchContent.Content = null;
        IsPatchOpen = false;
        _focusBeforePatch?.Focus();
        _focusBeforePatch = null;
        completion.TrySetResult(choice);
    }

    private async Task ConfirmCloseWithPatchesAsync()
    {
        _confirmingClose = true;

        try
        {
            if (!await TryLeaveWorkspaceAsync())
                return;

            _allowCloseWithPatches = true;
            Close();
        }
        finally
        {
            _confirmingClose = false;
        }
    }
}
