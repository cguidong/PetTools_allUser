#nullable enable
using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Standalone, physically encapsulated settings section for Custom Goal countdown mode.
/// Owns its own TextBox/CalendarDatePicker controls and mode flag; has zero access to
/// SettingsWindow internals or other sections.
/// </summary>
internal sealed class CustomGoalSection : ISettingsSection
{
    private readonly Settings initial;
    private readonly SettingsThemePalette palette;
    private readonly IWidgetSettingsBridge bridge;
    private readonly Func<Thickness?, Border> createCardBorder;
    private readonly Action<TextBox> hideClearButton;
    private readonly Action onChanged;

    private TextBox? nameBox;
    private CalendarDatePicker? datePicker;

    internal bool Enabled { get; set; }

    internal CustomGoalSection(
        Settings initial,
        SettingsThemePalette palette,
        IWidgetSettingsBridge bridge,
        Func<Thickness?, Border> createCardBorder,
        Action<TextBox> hideClearButton,
        Action onChanged)
    {
        this.initial = initial;
        this.palette = palette;
        this.bridge = bridge;
        this.createCardBorder = createCardBorder;
        this.hideClearButton = hideClearButton;
        this.onChanged = onChanged;
        Enabled = initial.CustomGoalEnabled;
    }

    public FrameworkElement BuildView()
    {
        var card = createCardBorder(new Thickness(16, 14, 16, 14));
        var panel = new StackPanel { Spacing = 12 };

        var nameRow = new Grid { ColumnSpacing = 12 };
        nameRow.ColumnDefinitions.Add(new ColumnDefinition());
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        nameRow.Children.Add(new TextBlock { Text = "目标名称", FontSize = 13, Foreground = palette.Ink, VerticalAlignment = VerticalAlignment.Center });
        nameBox = new TextBox
        {
            Width = 176,
            PlaceholderText = "如：考研、考公、旅行",
            Text = initial.CustomGoalName ?? "",
            MaxLength = 14,
            FontSize = 13,
            FontFamily = AppTypography.Ui,
            CornerRadius = new CornerRadius(9),
            Background = palette.InputBackground,
            Foreground = palette.Ink,
            SelectionHighlightColor = palette.AccentBlue,
            SelectionHighlightColorWhenNotFocused = palette.AccentBlue,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        nameBox.Loaded += (_, __) => hideClearButton(nameBox);
        var wrappedName = InputFocusShadow.Wrap(nameBox);
        Grid.SetColumn(wrappedName, 1);
        nameRow.Children.Add(wrappedName);
        panel.Children.Add(nameRow);

        panel.Children.Add(new Border { Height = 1, Background = palette.Divider });

        var dateRow = new Grid { ColumnSpacing = 12 };
        dateRow.ColumnDefinitions.Add(new ColumnDefinition());
        dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dateRow.Children.Add(new TextBlock { Text = "目标日期", FontSize = 13, Foreground = palette.Ink, VerticalAlignment = VerticalAlignment.Center });

        var goalCompactCal = new Style { TargetType = typeof(CalendarView) };
        if (Application.Current.Resources.TryGetValue("DefaultCalendarViewStyle", out var goalDefaultCal) && goalDefaultCal is Style goalCalBase)
            goalCompactCal.BasedOn = goalCalBase;
        goalCompactCal.Setters.Add(new Setter(FrameworkElement.WidthProperty, 240d));
        goalCompactCal.Setters.Add(new Setter(FrameworkElement.HeightProperty, 292d));
        goalCompactCal.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
        goalCompactCal.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0d));
        goalCompactCal.Setters.Add(new Setter(CalendarView.DayItemFontSizeProperty, 13d));
        goalCompactCal.Setters.Add(new Setter(CalendarView.MonthYearItemFontSizeProperty, 13d));
        goalCompactCal.Setters.Add(new Setter(CalendarView.DayItemMarginProperty, new Thickness(0)));

        var goalCompactDay = new Style { TargetType = typeof(CalendarViewDayItem) };
        if (Application.Current.Resources.TryGetValue(typeof(CalendarViewDayItem), out var goalDefaultDay) && goalDefaultDay is Style goalDayBase)
            goalCompactDay.BasedOn = goalDayBase;
        goalCompactDay.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 32d));
        goalCompactDay.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 32d));
        goalCompactDay.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        goalCompactDay.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        goalCompactCal.Setters.Add(new Setter(CalendarView.CalendarViewDayItemStyleProperty, goalCompactDay));

        datePicker = new CalendarDatePicker
        {
            Width = 176,
            Height = 36,
            MinWidth = 0,
            DateFormat = "{year.full}-{month.integer(2)}-{day.integer(2)}",
            PlaceholderText = "选择目标日期",
            FontSize = 13,
            FontFamily = AppTypography.Ui,
            Background = palette.InputBackground,
            Foreground = palette.Ink,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(9),
            CalendarViewStyle = goalCompactCal,
            VerticalAlignment = VerticalAlignment.Center
        };
        datePicker.Resources.SetResource("CalendarDatePickerBackgroundPointerOver", palette.TimeHover);
        datePicker.Resources.SetResource("CalendarDatePickerBackgroundPressed", palette.TimePressed);
        if (DateTime.TryParseExact((initial.CustomGoalDate ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsedGoalDate))
            datePicker.Date = new DateTimeOffset(parsedGoalDate);
        else
            datePicker.Date = new DateTimeOffset(DateTime.Today.AddDays(30));

        Grid.SetColumn(datePicker, 1);
        dateRow.Children.Add(datePicker);
        panel.Children.Add(dateRow);

        panel.Children.Add(new TextBlock
        {
            Text = "原下班配置会保留，随时可切回",
            FontSize = 11.5,
            Foreground = palette.SubInk,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        });

        nameBox.TextChanged += (_, __) => { onChanged(); EmitPreview(); };
        datePicker.DateChanged += (_, __) => { onChanged(); EmitPreview(); };

        card.Child = panel;
        return card;
    }

    internal void EmitPreview()
    {
        string n = Logic.TruncateSafe(nameBox?.Text, 14);
        string d = datePicker?.Date.HasValue == true
            ? datePicker.Date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "";
        string start = !string.IsNullOrWhiteSpace(initial.CustomGoalStartDate)
            ? initial.CustomGoalStartDate
            : DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        bridge.PreviewCustomGoal(new CustomGoalPreview(Enabled, n, d, start));
    }

    public void CollectDraft(Settings draft)
    {
        string pickedDate = datePicker?.Date is DateTimeOffset gd
            ? gd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "";
        draft.CustomGoalEnabled = Enabled;
        draft.CustomGoalName = Logic.TruncateSafe(nameBox?.Text, 14);
        draft.CustomGoalDate = pickedDate;
        draft.CustomGoalStartDate = Enabled
            ? (string.Equals(initial.CustomGoalDate, pickedDate, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(initial.CustomGoalStartDate)
                ? initial.CustomGoalStartDate
                : DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : initial.CustomGoalStartDate;
    }
}
