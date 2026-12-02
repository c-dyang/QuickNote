using System;
using CalDavService;

namespace LocalCal.Tests
{
    /// <summary>
    /// 工厂本身的规则（不需要存储）：时间归一化、全天对齐、复制换 uid。
    /// 端到端「工厂产物能被服务落盘」在契约用例里跑两遍后端。
    /// </summary>
    public sealed class CalDtoFactoryTests
    {
        [Fact]
        public void CreateEvent_Timed_KeepsWallClockWithLocalOffset()
        {
            var dto = CalDtoFactory.CreateEvent(
                "evt-1", "评审", new DateTime(2026, 11, 28, 9, 30, 0), new DateTime(2026, 11, 28, 11, 0, 0), false, "说明");

            Assert.Equal("evt-1", dto.Uid);
            Assert.Equal("评审", dto.Summary);
            Assert.Equal(9, dto.Start.Hour);
            Assert.Equal(30, dto.Start.Minute);
            Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(dto.Start.DateTime), dto.Start.Offset);
            Assert.Equal(2 * 60 - 30, (int)(dto.End - dto.Start).TotalMinutes);
            Assert.False(dto.IsAllDay);
            Assert.Equal("说明", dto.Description);
        }

        [Fact]
        public void CreateEvent_Timed_EndNotAfterStart_GetsOneHour()
        {
            var start = new DateTime(2026, 11, 28, 9, 0, 0);
            var dto = CalDtoFactory.CreateEvent("k", "x", start, start, false, null);

            Assert.Equal(TimeSpan.FromHours(1), dto.End - dto.Start);
        }

        [Fact]
        public void CreateEvent_AllDay_SnapsToMidnightAndKeepsSingleDay()
        {
            var dto = CalDtoFactory.CreateEvent(
                "allday", "团建", new DateTime(2026, 12, 1, 13, 45, 0), new DateTime(2026, 12, 1, 18, 0, 0), true, null);

            Assert.True(dto.IsAllDay);
            Assert.Equal(new DateTime(2026, 12, 1), dto.Start.Date);
            Assert.Equal(TimeSpan.Zero, dto.Start.TimeOfDay);
            Assert.Equal(new DateTime(2026, 12, 2), dto.End.Date);
            Assert.Equal(1, (dto.End.Date - dto.Start.Date).Days);
        }

        [Fact]
        public void CreateEvent_NullArguments_BecomeEmptyStrings()
        {
            var dto = CalDtoFactory.CreateEvent(
                null, null, new DateTime(2026, 12, 1, 9, 0, 0), new DateTime(2026, 12, 1, 10, 0, 0), false, null);

            Assert.Equal(string.Empty, dto.Uid);
            Assert.Equal(string.Empty, dto.Summary);
            Assert.Null(dto.Description);
        }

        [Fact]
        public void WithUid_KeepsEveryOtherField()
        {
            var source = CalDtoFactory.CreateEvent(
                "old-uid", "标题", new DateTime(2026, 12, 2, 9, 0, 0), new DateTime(2026, 12, 2, 10, 0, 0), false, "说明");

            var copy = CalDtoFactory.WithUid(source, "new-uid");

            Assert.Equal("new-uid", copy.Uid);
            Assert.Equal(source.Summary, copy.Summary);
            Assert.Equal(source.Start, copy.Start);
            Assert.Equal(source.End, copy.End);
            Assert.Equal(source.IsAllDay, copy.IsAllDay);
            Assert.Equal(source.Description, copy.Description);
            Assert.Equal("old-uid", source.Uid);
        }
    }
}
