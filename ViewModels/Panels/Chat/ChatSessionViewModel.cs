using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RevZ.Core.AI;

namespace RevZ.ViewModels.Panels.Chat;

public partial class ChatSessionViewModel : ObservableObject
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Title => Messages.OfType<UserChatMessage>().FirstOrDefault()?.Text is { } text
        ? text.Length > 28 ? text[..28] + "…" : text
        : "New chat";

    internal DateTime TaskStartTime;
    
    public bool IsCurrent
    {
        get;
        set => SetProperty(ref field, value);
    }

    public ObservableCollection<ChatMessage> Messages { get; } = [];
    public IRelayCommand SendCommand { get; }
    public IRelayCommand StopCommand { get; }
    public ObservableCollection<string> Models { get; } = [];
    public AiClient Client { get; }
    public bool HasMessages => Messages.Count > 0;
    public bool NoMessagesShown => !HasMessages;

    private ThinkChatMessage? _thinkingMessage;

    private CancellationTokenSource? _responseCancellation;
    private QuestionChatMessage? _pendingQuestion;

    public bool IsProcessing
    {
        get;
        private set
        {
            if (!SetProperty(ref field, value))
                return;

            SendCommand.NotifyCanExecuteChanged();
            StopCommand.NotifyCanExecuteChanged();
        }
    }

    [ObservableProperty]
    private string _inputText = string.Empty;
    [ObservableProperty]
    private string? _selectedModel;

    public IReadOnlyList<string> ReasoningEffortOptions => Client.GetReasoningEfforts(SelectedModel);

    private readonly List<string> _prompts = [
        "Rename the variables...",
        "Explain this function...",
        "Rename the functions...",
        "Find the main function...",
        "Analyze this binary..."
    ];
    public string RandomText => _prompts[Random.Shared.Next(_prompts.Count)];

    [ObservableProperty]
    private string _selectedReasoningEffort = ReasoningEfforts.Default;

    partial void OnSelectedReasoningEffortChanged(string value)
    {
        var selected = ReasoningEffortOptions.Contains(value) ? value : ReasoningEfforts.Default;
        if (selected != value)
        {
            SelectedReasoningEffort = selected;
            return;
        }
        Client.ReasoningEffort = selected;
    }

    public ChatSessionViewModel(AiClient ai)
    {
        Client = ai;
        _selectedModel = string.IsNullOrWhiteSpace(ai.Model) ? null : ai.Model;
        SelectedReasoningEffort = ai.ReasoningEffort;
        Client.ActivityReported += OnAiActivity;
        Client.QuestionRequested = ShowQuestionsAsync;
        Messages.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasMessages));
            OnPropertyChanged(nameof(NoMessagesShown));
            OnPropertyChanged(nameof(Title));
        };
        SendCommand = new RelayCommand(() => _ = SendAsync(),
            () => !IsProcessing && !string.IsNullOrWhiteSpace(InputText));
        StopCommand = new RelayCommand(Stop, () => IsProcessing);
        SendCommand.NotifyCanExecuteChanged();
    }

    private async Task<IReadOnlyDictionary<string, object?>?> ShowQuestionsAsync(AiQuestionRequest request)
    {
        var completion = new TaskCompletionSource<IReadOnlyDictionary<string, object?>?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_thinkingMessage is not null)
                _thinkingMessage.IsWorking = false;

            var question = new QuestionChatMessage(request, completion, CancelResponse);
            _pendingQuestion = question;
            Messages.Add(question);
        });

        try
        {
            return await completion.Task;
        }
        finally
        {
            if (_pendingQuestion?.Completion == completion)
                _pendingQuestion = null;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_thinkingMessage is not null && IsProcessing)
                    _thinkingMessage.IsWorking = true;
            });
        }
    }

    public void Stop()
    {
        _pendingQuestion?.Cancel();
        CancelResponse();
    }

    private void CancelResponse() => _responseCancellation?.Cancel();

    private void OnAiActivity(AiActivity activity)
    {
        var working = _thinkingMessage;
        Dispatcher.UIThread.Post(() =>
        {
            if (working is null || !ReferenceEquals(working, _thinkingMessage))
                return;

            var existing = working.ToolCalls.FirstOrDefault(tool => tool.ActivityId == activity.Id);
            if (existing is not null)
            {
                existing.ActivityDetails = activity.Details;
                existing.ActivityOutput = activity.Output;
                existing.OnActivityUpdated();
            }
            else
            {
                working.ToolCalls.Add(new ToolCallChatMessage
                {
                    ToolName = activity.ToolName,
                    ActivityId = activity.Id,
                    ActivityDetails = activity.Details,
                    ActivityOutput = activity.Output,
                    Timestamp = DateTime.Now
                });
            }
        });
    }

    private async Task SendAsync()
    {
        TaskStartTime = DateTime.Now;
        
        var text = InputText.Trim();
        if (string.IsNullOrWhiteSpace(text) || IsProcessing) return;

        // add user message to UI
        Messages.Add(new UserChatMessage { Text = text, Timestamp = DateTime.Now });
        InputText = string.Empty;

        if (!Client.IsConfigured || !Client.IsEnabled)
        {
            Messages.Add(new AssistantChatMessage(this) { Text = "[LLM not configured or disabled]", Timestamp = DateTime.Now });
            return;
        }

        _thinkingMessage = new ThinkChatMessage { Text = "Working", Timestamp = DateTime.Now };
        var workingMessage = _thinkingMessage;
        var elapsed = Stopwatch.StartNew();
        var workingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        workingTimer.Tick += (_, _) => workingMessage.UpdateElapsed(elapsed.Elapsed);
        workingMessage.UpdateElapsed(elapsed.Elapsed);
        workingTimer.Start();
        Messages.Add(_thinkingMessage);
        
        using var cancellation = new CancellationTokenSource();
        _responseCancellation = cancellation;
        IsProcessing = true;

        try
        {
            // Build conversation from existing messages (exclude placeholder)
            var convo = Messages
                .Where(m => m is not ToolCallChatMessage
                            && m is not ThinkChatMessage
                            && m is not QuestionChatMessage)
                .Select(m => (role: m is UserChatMessage ? "user" : "assistant", content: m.Text))
                .ToList();

            var response = await Client.Chat(convo, cancellation.Token);

            Messages.Add(new AssistantChatMessage(this) { Text = response, Timestamp = DateTime.Now });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[LLM Error] {ex}");
            Messages.Add(new AssistantChatMessage(this) { Text = "[LLM Error] " + ex.Message, Timestamp = DateTime.Now });
        }
        finally
        {
            workingTimer.Stop();
            elapsed.Stop();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            if (ReferenceEquals(_responseCancellation, cancellation))
                _responseCancellation = null;
            
            IsProcessing = false;

            if (_thinkingMessage is { } working)
            {
                working.Complete(elapsed.Elapsed);

                if (working.ToolCalls.Count == 0)
                    Messages.Remove(working);
            }
        }
    }

    partial void OnInputTextChanged(string value)
    {
        SendCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedModelChanged(string? value)
    {
        Client.Model = value ?? string.Empty;
        
        if (!ReasoningEffortOptions.Contains(SelectedReasoningEffort))
            SelectedReasoningEffort = ReasoningEfforts.Default;
        
        OnPropertyChanged(nameof(ReasoningEffortOptions));
    }

    public void UpdateProviderConfiguration(AiConfig config)
    {
        Client.UpdateConfiguration(config);
        
        if (!ReasoningEffortOptions.Contains(SelectedReasoningEffort))
            SelectedReasoningEffort = ReasoningEfforts.Default;
        
        OnPropertyChanged(nameof(ReasoningEffortOptions));
    }

    public void SetModels(IEnumerable<string> models)
    {
        var availableModels = models
            .Where(model => !string.IsNullOrWhiteSpace(model))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // Discovery is best effort. Keep the current model visible if a provider
        // is temporarily unavailable instead of leaving the selector unusable.
        if (availableModels.Length == 0)
        {
            if (!string.IsNullOrWhiteSpace(SelectedModel) && !Models.Contains(SelectedModel))
                Models.Add(SelectedModel);
            return;
        }

        Models.Clear();
        foreach (var model in availableModels)
            Models.Add(model);

        if (SelectedModel is null || !Models.Contains(SelectedModel))
            SelectedModel = Models.FirstOrDefault();
    }
}

public abstract class ChatMessage : ObservableObject
{
    public string Text { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }

    public void OnTextUpdated() => OnPropertyChanged(nameof(Text));
}

public sealed class UserChatMessage : ChatMessage;

public sealed class ThinkChatMessage : ChatMessage
{
    public ObservableCollection<ToolCallChatMessage> ToolCalls { get; } = [];

    public bool IsExpanded
    {
        get;
        set => SetProperty(ref field, value);
    }

    public bool IsWorking
    {
        get;
        set => SetProperty(ref field, value);
    } = true;

    public void Complete(TimeSpan duration)
    {
        Text = $"Worked for {FormatDuration(duration)}";
        IsWorking = false;
        OnTextUpdated();
    }

    public void UpdateElapsed(TimeSpan duration)
    {
        Text = $"Working for {FormatDuration(duration)}";
        OnTextUpdated();
    }

    private static string FormatDuration(TimeSpan duration)
    {
        var hours = Math.Max(0, (int)duration.TotalHours);
        var minutes = Math.Max(0, duration.Minutes);
        var seconds = Math.Max(0, duration.Seconds);
        return hours > 0 ? $"{hours}h {minutes}m {seconds}s"
            : minutes > 0 ? $"{minutes}m {seconds}s"
            : $"{seconds}s";
    }
}

public sealed class AssistantChatMessage(ChatSessionViewModel viewModel) : ChatMessage
{
    private readonly DateTime _endTime = DateTime.Now;

    public string WorkTime {
        get
        {
            var duration = _endTime - viewModel.TaskStartTime;
            var parts = new List<string>();

            if (duration.Days > 0) parts.Add($"{duration.Days}d");
            if (duration.Hours > 0) parts.Add($"{duration.Hours}h");
            if (duration.Minutes > 0) parts.Add($"{duration.Minutes}m");
            if (duration.Seconds > 0) parts.Add($"{duration.Seconds}s");

            return string.Join(" ", parts);
        }
    }
}

public sealed class QuestionChatMessage : ChatMessage
{
    private readonly TaskCompletionSource<IReadOnlyDictionary<string, object?>?> _completion;
    private readonly Action _cancelExecution;

    public QuestionChatMessage(
        AiQuestionRequest request,
        TaskCompletionSource<IReadOnlyDictionary<string, object?>?> completion,
        Action cancelExecution)
    {
        Title = request.Title;
        Questions = new ObservableCollection<QuestionPromptViewModel>(
            request.Questions.Select(question => new QuestionPromptViewModel(question)));
        _completion = completion;
        _cancelExecution = cancelExecution;
        
        foreach (var question in Questions)
            question.Changed += OnQuestionChanged;
        
        SubmitCommand = new RelayCommand(Submit, () => !IsAnswered && Questions.All(question => question.IsValid));
        CancelCommand = new RelayCommand(Cancel, () => !IsAnswered);
    }

    public string Title { get; }
    public ObservableCollection<QuestionPromptViewModel> Questions { get; }
    public IRelayCommand SubmitCommand { get; }
    public IRelayCommand CancelCommand { get; }
    public TaskCompletionSource<IReadOnlyDictionary<string, object?>?> Completion => _completion;

    public bool IsAnswered
    {
        get;
        private set => SetProperty(ref field, value);
    }

    public string AnswerSummary { get; private set; } = string.Empty;

    private void OnQuestionChanged()
    {
        SubmitCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(AnswerSummary));
    }

    private void Submit()
    {
        if (IsAnswered || Questions.Any(question => !question.IsValid))
            return;

        var answers = Questions
            .Where(question => question.Value is not null)
            .ToDictionary(question => question.Key, question => question.Value, StringComparer.Ordinal);
        AnswerSummary = string.Join(" · ", Questions
            .Select(question => question.DisplayValue)
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        IsAnswered = true;
        _completion.TrySetResult(answers);
        SubmitCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(AnswerSummary));
    }

    public void Cancel()
    {
        if (IsAnswered)
            return;

        IsAnswered = true;
        AnswerSummary = "Cancelled";
        _cancelExecution();
        _completion.TrySetResult(null);
        SubmitCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(AnswerSummary));
    }
}

public sealed class QuestionPromptViewModel : ObservableObject
{
    private readonly AiQuestion _question;

    public QuestionPromptViewModel(AiQuestion question)
    {
        _question = question;
        Options = new ObservableCollection<QuestionOptionViewModel>(
            question.Options.Select(option => new QuestionOptionViewModel(option, $"question_{question.Key}")));
        foreach (var option in Options)
            option.Changed += OnOptionChanged;
    }

    public event Action? Changed;
    public string Key => _question.Key;
    public string Header => _question.Header;
    public string Question => _question.Question;
    public bool IsMultiple => _question.Multiple;
    public bool ShowOptions => Options.Count > 0;
    public bool ShowSingleOptions => ShowOptions && !IsMultiple;
    public bool ShowCustomOption => _question.Custom && Options.Count > 0;
    public bool ShowStandaloneInput => Options.Count == 0;
    public bool ShowCustomRadio => _question.Custom && Options.Count > 0 && !IsMultiple;
    public bool ShowCustomCheckBox => _question.Custom && Options.Count > 0 && IsMultiple;
    public string CustomGroupName => $"question_{_question.Key}";
    public ObservableCollection<QuestionOptionViewModel> Options { get; }

    public bool IsCustomSelected
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                Changed?.Invoke();
        }
    }

    public AiQuestionOption? SelectedOption
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                Changed?.Invoke();
        }
    }

    public string CustomAnswer
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
            {
                if (Options.Count > 0 && !IsCustomSelected && !string.IsNullOrWhiteSpace(value))
                    IsCustomSelected = true;
                Changed?.Invoke();
            }
        }
    } = string.Empty;

    public bool IsValid => !_question.Required || Value is not null;

    public object? Value
    {
        get
        {
            if (IsMultiple)
            {
                var values = Options.Where(option => option.IsSelected).Select(option => option.Value).ToList();
                if ((Options.Count == 0 || IsCustomSelected) && !string.IsNullOrWhiteSpace(CustomAnswer))
                    values.Add(CustomAnswer.Trim());
                return values.Count == 0 ? null : values.ToArray();
            }

            if ((Options.Count == 0 || IsCustomSelected) && !string.IsNullOrWhiteSpace(CustomAnswer))
                return CustomAnswer.Trim();
            return Options.FirstOrDefault(option => option.IsSelected)?.Value;
        }
    }

    public string DisplayValue => Value switch
    {
        string[] values => string.Join(", ", values),
        _ => Value?.ToString() ?? string.Empty
    };

    private void OnOptionChanged() => Changed?.Invoke();
}

public sealed class QuestionOptionViewModel(AiQuestionOption option, string groupName) : ObservableObject
{
    public event Action? Changed;
    public string Value { get; } = option.Value;
    public string Label { get; } = option.Label;
    public string? Description { get; } = option.Description;
    public string GroupName { get; } = groupName;
    public string Display => string.IsNullOrWhiteSpace(Description) ? Label : $"{Label} — {Description}";

    public bool IsSelected
    {
        get;
        set
        {
            if (SetProperty(ref field, value))
                Changed?.Invoke();
        }
    }
}

public sealed class ToolCallChatMessage : ChatMessage
{
    public string ToolName
    {
        get => Text;
        set
        {
            Text = value;
            OnPropertyChanged(nameof(Text));
            OnPropertyChanged();
        }
    }

    public string FormattedMessage => $"Ran {ToolName}";

    public string ActivityDetails { get; set; } = string.Empty;
    public string ActivityOutput { get; set; } = string.Empty;
    public bool HasActivityDetails => !string.IsNullOrWhiteSpace(ActivityDetails) && ActivityDetails.Trim() != "{}";
    public bool HasActivityOutput => !string.IsNullOrWhiteSpace(ActivityOutput);
    public string ActivityId { get; init; } = string.Empty;

    public bool IsActivityExpanded
    {
        get;
        set => SetProperty(ref field, value);
    }

    public void OnActivityUpdated()
    {
        OnPropertyChanged(nameof(ActivityDetails));
        OnPropertyChanged(nameof(HasActivityDetails));
        OnPropertyChanged(nameof(ActivityOutput));
        OnPropertyChanged(nameof(HasActivityOutput));
    }

}
