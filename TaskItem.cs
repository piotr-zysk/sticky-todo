using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Threading;

namespace StickyTodo;

public class TaskItem : INotifyPropertyChanged
{
    public Guid Id { get; init; } = Guid.NewGuid();
    Guid? _parentId;
    public Guid? ParentId { get => _parentId; init => _parentId = value; }
    public DateTimeOffset? SubtasksDeletedAt { get; set; }
    public ObservableCollection<TaskItem> Children { get; } = new();
    readonly HashSet<TaskItem> _observedChildren = new();
    public bool HasSubtasks => Children.Count != 0;
    bool _isBlocked;
    public bool IsBlocked { get => _isBlocked; internal set { if (_isBlocked == value) return; _isBlocked = value; Raise(); } }

    public TaskItem() => Children.CollectionChanged += (_, _) => OnChildrenChanged();

    void OnChildrenChanged()
    {
        var current = Children.ToHashSet();
        foreach (var child in _observedChildren.Except(current))
            child.PropertyChanged -= OnChildChanged;
        foreach (var child in current.Except(_observedChildren))
            child.PropertyChanged += OnChildChanged;
        _observedChildren.Clear();
        _observedChildren.UnionWith(current);
        Raise(nameof(HasSubtasks));
        Raise(nameof(IsOverdueInSubtree));
    }

    void OnChildChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IsOverdueInSubtree))
            Raise(nameof(IsOverdueInSubtree));
    }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public void Touch() => UpdatedAt = NextTimestamp(UpdatedAt);
    internal void ApplyMove(Guid? parentId, DateTimeOffset updatedAt)
    {
        _parentId = parentId;
        UpdatedAt = updatedAt;
    }
    public static DateTimeOffset NextTimestamp(DateTimeOffset previous)
    {
        var now = DateTimeOffset.UtcNow;
        return now > previous ? now : previous.AddTicks(1);
    }
    string _title = "";
    DateTime? _date;
    TimeSpan? _time;
    bool _high, _done, _editTitle, _editDue, _hasDetails;
    int _drop;

    public DispatcherTimer? RemoveTimer;
    internal Func<TaskItem, bool>? ConfirmCompletion { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    public string Title { get => _title; set { if (_title == value) return; _title = value; Touch(); Raise(); } }
    public bool IsHigh { get => _high; set { if (_high == value) return; _high = value; Touch(); Raise(); } }
    public bool IsDone
    {
        get => _done;
        set
        {
            if (_done == value) return;
            if (value && ConfirmCompletion?.Invoke(this) == false) { Raise(); return; }
            _done = value;
            Touch();
            Raise();
            Raise(nameof(IsOverdue));
            Raise(nameof(IsOverdueInSubtree));
        }
    }
    public bool IsEditingTitle { get => _editTitle; set { _editTitle = value; Raise(); } }
    public bool IsEditingDue { get => _editDue; set { _editDue = value; Raise(); } }
    public bool HasDetails { get => _hasDetails; set { if (_hasDetails == value) return; _hasDetails = value; Raise(); } }
    public int DropMarker { get => _drop; set { _drop = value; Raise(); } }

    DateTime? _editDate;
    public DateTime? EditDate { get => _editDate; set { _editDate = value; Raise(); } }
    string _editTitleText = "";
    public string EditTitle { get => _editTitleText; set { _editTitleText = value; Raise(); } }
    int? _eh, _em;
    public int? EditHour { get => _eh; set { _eh = value; Raise(); Raise(nameof(EditTimeText)); } }
    public int? EditMinute { get => _em; set { _em = value; Raise(); Raise(nameof(EditTimeText)); } }
    public string EditTimeText => _eh.HasValue ? $"Time: {_eh:00}:{(_em ?? 0):00}" : "Time: none";

    public DateTime? DueDate => _date;
    public TimeSpan? DueTime => _time;

    public void SetDue(DateTime? date, TimeSpan? time)
    {
        date = date?.Date;
        time = date.HasValue ? time : null;
        if (_date == date && _time == time) return;
        _date = date?.Date;
        _time = date.HasValue ? time : null;
        Touch();
        Raise(nameof(DueDate));
        Raise(nameof(DueTime));
        Raise(nameof(DueText));
        Raise(nameof(IsOverdue));
        Raise(nameof(IsOverdueInSubtree));
    }

    public DateTime? Due => _date.HasValue ? _date.Value + (_time ?? new TimeSpan(23, 59, 59)) : null;

    public bool IsOverdue => !_done && Due.HasValue && Due.Value < DateTime.Now;
    public bool IsOverdueInSubtree => !_done && (IsOverdue || Children.Any(child => child.IsOverdueInSubtree));

    public string DueText => FormatDueText(DateTime.Now);

    public string FormatDueText(DateTime now)
    {
        if (!_date.HasValue) return "+ date";
        if (_time.HasValue)
        {
            var due = _date.Value + _time.Value;
            if (due > now - TimeSpan.FromHours(24)
                && due - now < TimeSpan.FromHours(24))
                return _time.Value.ToString(@"hh\:mm");
        }
        return _date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public bool HasDue => _date.HasValue;

    public void RefreshOverdue()
    {
        Raise(nameof(IsOverdue));
        Raise(nameof(IsOverdueInSubtree));
        Raise(nameof(DueText));
    }

    public string? DueSerialized => !_date.HasValue
        ? null
        : _date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (_time.HasValue ? " " + _time.Value.ToString(@"hh\:mm") : "");

    public static bool TryParseTime(string text, out TimeSpan ts)
    {
        ts = default;
        text = text.Trim();
        if (text.Length is >= 1 and <= 4 && text.All(c => c is >= '0' and <= '9'))
            text = text.Length <= 2 ? text + ":00" : text.Insert(text.Length - 2, ":");
        return TimeSpan.TryParseExact(text, new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out ts)
               && ts >= TimeSpan.Zero && ts < TimeSpan.FromHours(24);
    }
}
