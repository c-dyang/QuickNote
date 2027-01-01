using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using QuickNote.Cs.Services;

namespace QuickNote.Cs.Views
{
    /// <summary>
    /// 卡Y：事件编辑对话框 —— 标题 / 全天 / 开始 HH:mm / 结束 HH:mm / 日历。
    ///
    /// 只做三件事：预填当前值、校验输入格式、把结果交给调用方。
    /// 具体的写入在 <see cref="CalendarPanelView.UpdateEventAsync"/>（→ PanelCalendarSource → ICalendarService），
    /// 本窗口不碰网络、不碰 md 文件。
    /// </summary>
    public partial class CalEventDialog : Window
    {
        private const int DefaultStartMinute = 9 * 60;
        private const int DefaultDurationMinutes = 60;

        internal CalEventDialog(PanelEventItem item, IList<PanelCalendar> calendars, string currentCalendarId)
        {
            InitializeComponent();

            AllDay = item == null || item.AllDay;
            SummaryText = item == null ? string.Empty : (item.Summary ?? string.Empty);

            int startMin = item == null ? DefaultStartMinute : item.StartMin;
            int endMin = item == null ? DefaultStartMinute + DefaultDurationMinutes : item.EndMin;
            if (startMin < 0) startMin = DefaultStartMinute;
            if (endMin <= startMin) endMin = startMin + DefaultDurationMinutes;
            StartMinute = startMin;
            EndMinute = endMin;

            SummaryBox.Text = SummaryText;
            AllDayCheck.IsChecked = AllDay;
            StartBox.Text = FormatMinute(startMin);
            EndBox.Text = FormatMinute(endMin);
            UpdateTimeInputsEnabled();

            SelectedCalendarId = currentCalendarId;
            if (calendars != null)
            {
                for (int i = 0; i < calendars.Count; i++)
                {
                    PanelCalendar cal = calendars[i];
                    if (cal == null) continue;
                    string name = string.IsNullOrWhiteSpace(cal.Name) ? cal.Id : cal.Name;
                    CalendarCombo.Items.Add(new ComboBoxItem { Content = name, Tag = cal.Id });
                    if (!string.IsNullOrEmpty(currentCalendarId)
                        && string.Equals(cal.Id, currentCalendarId, StringComparison.Ordinal))
                    {
                        CalendarCombo.SelectedIndex = CalendarCombo.Items.Count - 1;
                    }
                }
            }
            if (CalendarCombo.SelectedIndex < 0 && CalendarCombo.Items.Count > 0) CalendarCombo.SelectedIndex = 0;
            CalendarCombo.IsEnabled = false;   // 当前面板只有一个写入口：只展示，不给改（避免造出"改到别的日历"的半截语义）
        }

        /// <summary>标题（原始输入，未 trim —— trim 由数据源口径决定）。</summary>
        public string SummaryText { get; private set; }

        public bool AllDay { get; private set; }

        /// <summary>开始时间（当天分钟数，0–1439；全天时为 -1）。</summary>
        public int StartMinute { get; private set; }

        /// <summary>结束时间（当天分钟数，0–1439；全天时为 -1）。</summary>
        public int EndMinute { get; private set; }

        public string SelectedCalendarId { get; private set; }

        private void OnAllDayChanged(object sender, RoutedEventArgs e)
        {
            UpdateTimeInputsEnabled();
        }

        private void UpdateTimeInputsEnabled()
        {
            bool allDay = AllDayCheck == null || AllDayCheck.IsChecked == true;
            if (StartBox != null) StartBox.IsEnabled = !allDay;
            if (EndBox != null) EndBox.IsEnabled = !allDay;
        }

        private void OnOkClick(object sender, RoutedEventArgs e)
        {
            string summary = (SummaryBox.Text ?? string.Empty).Trim();
            if (summary.Length == 0)
            {
                ShowHint("标题不能为空");
                return;
            }

            bool allDay = AllDayCheck.IsChecked == true;
            int startMin = EventTime.AllDayMinute;
            int endMin = EventTime.AllDayMinute;

            if (!allDay)
            {
                if (!TryParseMinute(StartBox.Text, out startMin) || startMin < 0)
                {
                    ShowHint("开始时间要 24 小时制的 HH:mm，例如 09:30");
                    return;
                }
                string endText = (EndBox.Text ?? string.Empty).Trim();
                if (endText.Length == 0) endMin = startMin + DefaultDurationMinutes;
                else if (!TryParseMinute(endText, out endMin) || endMin < 0)
                {
                    ShowHint("结束时间要 24 小时制的 HH:mm，例如 10:30");
                    return;
                }
                if (endMin <= startMin) endMin = startMin + DefaultDurationMinutes;
                if (endMin > EventTime.MinutesPerDay - 1) endMin = EventTime.MinutesPerDay - 1;
            }

            SummaryText = summary;
            AllDay = allDay;
            StartMinute = startMin;
            EndMinute = endMin;

            var picked = CalendarCombo.SelectedItem as ComboBoxItem;
            if (picked != null && picked.Tag is string) SelectedCalendarId = (string)picked.Tag;

            DialogResult = true;
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void ShowHint(string message)
        {
            if (HintText == null) return;
            HintText.Text = message ?? string.Empty;
            HintText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string FormatMinute(int minute)
        {
            if (minute < 0) return string.Empty;
            int m = minute > EventTime.MinutesPerDay - 1 ? EventTime.MinutesPerDay - 1 : minute;
            return (m / 60).ToString("00", CultureInfo.InvariantCulture)
                   + ":" + (m % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        private static bool TryParseMinute(string text, out int minute)
        {
            minute = -1;
            string s = (text ?? string.Empty).Trim();
            if (s.Length == 0) return false;

            int colon = s.IndexOf(':');
            if (colon <= 0 || colon >= s.Length - 1) return false;

            int h, m;
            if (!int.TryParse(s.Substring(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out h)) return false;
            if (!int.TryParse(s.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out m)) return false;
            if (h < 0 || h > 23 || m < 0 || m > 59) return false;

            minute = h * 60 + m;
            return true;
        }
    }
}
