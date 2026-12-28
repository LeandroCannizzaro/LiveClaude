namespace LiveClaude.App.ViewModels;

public enum OperationStatus
{
    Idle,
    Requested,
    Running,
    WaitingForUser,
    Succeeded,
    Failed
}

/// <summary>
/// Tracks an in-flight or recently completed UI operation on a specific resource (instance, host,
/// session, settings, etc.) with a monotonic generation token so stale completions never overwrite
/// newer commands.
/// </summary>
public sealed class OperationState : ObservableObject
{
    private OperationStatus _status = OperationStatus.Idle;
    private string _operationKind = "";
    private string _resourceId = "";
    private string _message = "";
    private string? _detail;
    private double? _progressPercent;
    private long _generation;

    public OperationStatus Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(IsIndeterminate));
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public string OperationKind
    {
        get => _operationKind;
        private set => SetProperty(ref _operationKind, value);
    }

    public string ResourceId
    {
        get => _resourceId;
        private set => SetProperty(ref _resourceId, value);
    }

    public string Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
                OnPropertyChanged(nameof(HasMessage));
        }
    }

    public string? Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    public double? ProgressPercent
    {
        get => _progressPercent;
        private set
        {
            if (SetProperty(ref _progressPercent, value))
            {
                OnPropertyChanged(nameof(HasProgressPercent));
                OnPropertyChanged(nameof(ProgressValue));
                OnPropertyChanged(nameof(IsIndeterminate));
            }
        }
    }

    public long Generation => _generation;

    public bool IsBusy => Status is OperationStatus.Requested or OperationStatus.Running or OperationStatus.WaitingForUser;

    public bool HasError => Status == OperationStatus.Failed;

    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    public bool HasProgressPercent => ProgressPercent.HasValue;

    public double ProgressValue => ProgressPercent ?? 0.0;

    public bool IsIndeterminate => IsBusy && !ProgressPercent.HasValue;

    public long Begin(string operationKind, string resourceId, string message, OperationStatus initialStatus = OperationStatus.Requested)
    {
        _generation++;
        OperationKind = operationKind;
        ResourceId = resourceId;
        Message = message;
        Detail = null;
        ProgressPercent = null;
        Status = initialStatus;
        return _generation;
    }

    public bool IsCurrent(long generation) => generation == _generation;

    public void Advance(long generation, OperationStatus status, string message, double? progressPercent = null, string? detail = null)
    {
        if (!IsCurrent(generation))
            return;

        Message = message;
        Detail = detail;
        ProgressPercent = progressPercent;
        Status = status;
    }

    public void Complete(long generation, string? message = null)
    {
        if (!IsCurrent(generation))
            return;

        ProgressPercent = null;
        Detail = null;
        Message = message ?? "";
        Status = string.IsNullOrWhiteSpace(message) ? OperationStatus.Idle : OperationStatus.Succeeded;
    }

    public void Fail(long generation, string error, string? detail = null)
    {
        if (!IsCurrent(generation))
            return;

        ProgressPercent = null;
        Message = error;
        Detail = detail;
        Status = OperationStatus.Failed;
    }

    public void Clear()
    {
        _generation++;
        OperationKind = "";
        ResourceId = "";
        Message = "";
        Detail = null;
        ProgressPercent = null;
        Status = OperationStatus.Idle;
    }
}
