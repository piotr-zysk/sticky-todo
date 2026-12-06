namespace StickyTodo;

public sealed class SettingsProfile
{
    public string? BackgroundColor { get; init; }
    public double? Opacity { get; init; }
    public int? ZoomPercent { get; init; }
    public bool? BoldHighPriority { get; init; }
    public int? ItemDeleteRetentionSeconds { get; init; }
    public int? MaxItemsToDisplay { get; init; }
    public int? DetailsAutoSaveIntervalSeconds { get; init; }

    internal static SettingsProfile Capture(AppearanceSettings settings, SettingsProfile? fields = null) => new()
    {
        BackgroundColor = fields == null || fields.BackgroundColor != null ? settings.BackgroundColor : null,
        Opacity = fields == null || fields.Opacity.HasValue ? settings.Opacity : null,
        ZoomPercent = fields == null || fields.ZoomPercent.HasValue ? settings.ZoomPercent : null,
        BoldHighPriority = fields == null || fields.BoldHighPriority.HasValue ? settings.BoldHighPriority : null,
        ItemDeleteRetentionSeconds = fields == null || fields.ItemDeleteRetentionSeconds.HasValue ? settings.ItemDeleteRetentionSeconds : null,
        MaxItemsToDisplay = fields == null || fields.MaxItemsToDisplay.HasValue ? settings.MaxItemsToDisplay : null,
        DetailsAutoSaveIntervalSeconds = fields == null || fields.DetailsAutoSaveIntervalSeconds.HasValue ? settings.DetailsAutoSaveIntervalSeconds : null
    };

    public void ApplyTo(AppearanceSettings settings)
    {
        if (ColorHelper.Normalize(BackgroundColor) is { } color) settings.BackgroundColor = color;
        if (Opacity is { } opacity && double.IsFinite(opacity)) settings.Opacity = Math.Clamp(opacity, 0.2, 1);
        if (ZoomPercent is { } zoom) settings.ZoomPercent = zoom;
        if (BoldHighPriority is { } bold) settings.BoldHighPriority = bold;
        if (ItemDeleteRetentionSeconds is { } retention) settings.ItemDeleteRetentionSeconds = retention;
        if (MaxItemsToDisplay is { } maxItems) settings.MaxItemsToDisplay = maxItems;
        if (DetailsAutoSaveIntervalSeconds is { } autoSave) settings.DetailsAutoSaveIntervalSeconds = autoSave;
    }
}
