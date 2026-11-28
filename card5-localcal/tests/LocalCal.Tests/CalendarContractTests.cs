using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CalDavService;
using FileStore;

namespace LocalCal.Tests
{
    /// <summary>
    /// 一套用例，跑在任何 <see cref="IFileStore"/> 上。
    ///
    /// 验收第 11 条要求「临时目录 IFileStore」与「内存 IFileStore」跑同一套用例且结果一致，
    /// 做法就是把这个抽象类实例化两次（<see cref="LocalStoreContractTests"/> /
    /// <see cref="MemoryStoreContractTests"/>）：用例只有一份，实现换了不会漏测。
    /// </summary>
    public abstract class CalendarContractTests : IDisposable
    {
        /// <summary>每个用例都要一份全新的、空的存储。</summary>
        protected abstract IFileStore NewStore();

        protected virtual void Cleanup()
        {
        }

        public void Dispose()
        {
            this.Cleanup();
        }

        // ============================================================
        // 1) 空根
        // ============================================================
        [Fact]
        public async Task EmptyRoot_ListsNoCalendars_AndDoesNotThrow()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            var calendars = await service.ListCalendarsAsync();
            Assert.NotNull(calendars);
            Assert.Empty(calendars);

            // 取一个从没建过的日历：返回空列表，不抛（目录不存在不是错误）。
            var events = await service.GetEventsAsync("nope", At(2026, 11, 1), At(2026, 12, 1));
            Assert.Empty(events);
        }

        // ============================================================
        // 2) 日历名：displayname.txt 首行 / 缺文件用目录名
        // ============================================================
        [Fact]
        public async Task CalendarDisplayName_FirstLineOfFile_ElseDirectoryName()
        {
            var store = this.NewStore();
            await store.MkDirAsync("work");
            await store.WriteTextAsync("work/displayname.txt", "工作\r\n第二行不该出现\r\n");
            await store.MkDirAsync("home");
            await store.MkDirAsync(".hidden");

            var service = new LocalCalService(store);
            var calendars = await service.ListCalendarsAsync();

            Assert.Equal(2, calendars.Count);

            var work = calendars.Single(c => c.Id == "work");
            Assert.Equal("工作", work.DisplayName);
            Assert.Equal("work", work.Href);

            var home = calendars.Single(c => c.Id == "home");
            Assert.Equal("home", home.DisplayName);

            Assert.DoesNotContain(calendars, c => c.Id == ".hidden");
        }

        // ============================================================
        // 3) Create 到不存在的日历 ⇒ 自动建目录
        // ============================================================
        [Fact]
        public async Task Create_IntoMissingCalendar_CreatesDirectory()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            var uid = await service.CreateEventAsync(
                "brand-new",
                CalDtoFactory.CreateEvent("", "周会", Wall(2026, 11, 28, 9, 0), Wall(2026, 11, 28, 10, 0), false, null));

            Assert.False(string.IsNullOrWhiteSpace(uid));

            var calendars = await service.ListCalendarsAsync();
            Assert.Contains(calendars, c => c.Id == "brand-new");

            var files = await store.ListAsync("brand-new");
            Assert.Single(files);
            Assert.EndsWith(".ics", files[0].Name, StringComparison.OrdinalIgnoreCase);
        }

        // ============================================================
        // 4) Create → Get 逐字段相等
        // ============================================================
        [Fact]
        public async Task Create_ThenGet_RoundTripsEveryField()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            var startWall = Wall(2026, 11, 28, 9, 30);
            var endWall = Wall(2026, 11, 28, 11, 30);
            var dto = CalDtoFactory.CreateEvent("evt-roundtrip", "需求评审", startWall, endWall, false, "带上原型");

            var uid = await service.CreateEventAsync("work", dto);
            Assert.Equal("evt-roundtrip", uid);

            var events = await service.GetEventsAsync("work", At(2026, 11, 28), At(2026, 11, 29));
            var actual = Assert.Single(events);

            Assert.Equal("需求评审", actual.Summary);
            Assert.Equal(At(2026, 11, 28, 9, 30), actual.Start);
            Assert.Equal(At(2026, 11, 28, 11, 30), actual.End);
            Assert.False(actual.IsAllDay);
            Assert.Equal("带上原型", actual.Description);

            // 时间要带本机偏移，不能退化成 UTC。
            Assert.Equal(TimeZoneInfo.Local.GetUtcOffset(startWall), actual.Start.Offset);

            // 文件落盘就是 <uid>.ics
            var files = await store.ListAsync("work");
            Assert.Equal("evt-roundtrip.ics", Assert.Single(files).Name);
        }

        // ============================================================
        // 5) 同 uid 二次 Create ⇒ 文件数守恒
        // ============================================================
        [Fact]
        public async Task Create_SameUidTwice_KeepsOneFile()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            var first = await service.CreateEventAsync(
                "work",
                CalDtoFactory.CreateEvent("evt-fixed", "第一版", Wall(2026, 11, 28, 9, 0), Wall(2026, 11, 28, 10, 0), false, null));
            var second = await service.CreateEventAsync(
                "work",
                CalDtoFactory.CreateEvent("evt-fixed", "第二版", Wall(2026, 11, 28, 9, 0), Wall(2026, 11, 28, 10, 0), false, null));

            Assert.Equal("evt-fixed", first);
            Assert.Equal(first, second);

            var files = await store.ListAsync("work");
            Assert.Single(files);

            var events = await service.GetEventsAsync("work", At(2026, 11, 28), At(2026, 11, 29));
            Assert.Equal("第二版", Assert.Single(events).Summary);
        }

        // ============================================================
        // 6) Update 改 Summary + Start
        // ============================================================
        [Fact]
        public async Task Update_ChangesSummaryAndStart_KeepsFileCount()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            await service.CreateEventAsync(
                "work",
                CalDtoFactory.CreateEvent("evt-up", "旧标题", Wall(2026, 11, 28, 9, 0), Wall(2026, 11, 28, 10, 0), false, null));

            await service.UpdateEventAsync(
                "work",
                CalDtoFactory.CreateEvent("evt-up", "新标题", Wall(2026, 11, 28, 15, 0), Wall(2026, 11, 28, 16, 0), false, null));

            var events = await service.GetEventsAsync("work", At(2026, 11, 28), At(2026, 11, 29));
            var actual = Assert.Single(events);
            Assert.Equal("新标题", actual.Summary);
            Assert.Equal(At(2026, 11, 28, 15, 0), actual.Start);

            var files = await store.ListAsync("work");
            Assert.Single(files);
        }

        // ============================================================
        // 7) Update 不存在的 uid ⇒ InvalidOperationException
        // ============================================================
        [Fact]
        public async Task Update_MissingUid_ThrowsInvalidOperationException()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);
            await store.MkDirAsync("work");

            var missing = CalDtoFactory.CreateEvent(
                "ghost", "不存在", Wall(2026, 11, 28, 9, 0), Wall(2026, 11, 28, 10, 0), false, null);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.UpdateEventAsync("work", missing));

            Assert.Empty(await store.ListAsync("work"));
        }

        // ============================================================
        // 8) Delete ⇒ 文件消失 / 再删返回 false
        // ============================================================
        [Fact]
        public async Task Delete_RemovesFile_SecondDeleteReturnsFalse()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            var uid = await service.CreateEventAsync(
                "work",
                CalDtoFactory.CreateEvent("evt-del", "要删的", Wall(2026, 11, 28, 9, 0), Wall(2026, 11, 28, 10, 0), false, null));

            Assert.True(await service.TryDeleteEventAsync("work", uid));
            Assert.Empty(await store.ListAsync("work"));
            Assert.Empty(await service.GetEventsAsync("work", At(2026, 11, 28), At(2026, 11, 29)));

            Assert.False(await service.TryDeleteEventAsync("work", uid));

            // 接口方法是 Task，删不掉也不抛（契约：返回成败而不是异常）。
            await service.DeleteEventAsync("work", uid);
        }

        // ============================================================
        // 9) 范围过滤
        // ============================================================
        [Fact]
        public async Task GetEvents_FiltersByRange_OnlyMiddleDayHits()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            await service.CreateEventAsync("work", CalDtoFactory.CreateEvent(
                "d27", "27 日", Wall(2026, 11, 27, 10, 0), Wall(2026, 11, 27, 11, 0), false, null));
            await service.CreateEventAsync("work", CalDtoFactory.CreateEvent(
                "d28", "28 日", Wall(2026, 11, 28, 10, 0), Wall(2026, 11, 28, 11, 0), false, null));
            await service.CreateEventAsync("work", CalDtoFactory.CreateEvent(
                "d29", "29 日", Wall(2026, 11, 29, 10, 0), Wall(2026, 11, 29, 11, 0), false, null));

            var events = await service.GetEventsAsync("work", At(2026, 11, 28, 0, 0), At(2026, 11, 28, 23, 59));

            var actual = Assert.Single(events);
            Assert.Equal("28 日", actual.Summary);

            var wide = await service.GetEventsAsync("work", At(2026, 11, 27), At(2026, 11, 30));
            Assert.Equal(3, wide.Count);
            Assert.Equal("27 日", wide[0].Summary);
        }

        // ============================================================
        // 10) 全天事件往返
        // ============================================================
        [Fact]
        public async Task AllDay_RoundTripsAsDates()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            await service.CreateEventAsync("work", CalDtoFactory.CreateEvent(
                "allday", "全天团建", Wall(2026, 12, 1, 0, 0), Wall(2026, 12, 2, 0, 0), true, "全天"));

            var events = await service.GetEventsAsync("work", At(2026, 12, 1, 0, 0), At(2026, 12, 1, 23, 59));
            var actual = Assert.Single(events);

            Assert.True(actual.IsAllDay);
            Assert.Equal(new DateTime(2026, 12, 1), actual.Start.Date);
            Assert.Equal(new DateTime(2026, 12, 2), actual.End.Date);
            Assert.Equal(TimeSpan.Zero, actual.Start.TimeOfDay);
            Assert.Equal("全天", actual.Description);

            var files = await store.ListAsync("work");
            var text = await store.ReadTextAsync(Assert.Single(files).Path);
            Assert.Contains("VALUE=DATE", text);

            // 全天事件不能只落在「当天的某一刻」，全天查询边缘（12-01 23:59）也要命中。
            var lateNight = await service.GetEventsAsync("work", At(2026, 12, 1, 23, 0), At(2026, 12, 1, 23, 59));
            Assert.Single(lateNight);
        }

        // ============================================================
        // 11) 生成的 uid 口径
        // ============================================================
        [Fact]
        public async Task Create_WithoutUid_GeneratesQnLocalUid_AndStaysAddressable()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            var uid = await service.CreateEventAsync("work", CalDtoFactory.CreateEvent(
                "", "Team Sync 周会", Wall(2026, 12, 3, 9, 0), Wall(2026, 12, 3, 10, 0), false, null));

            Assert.StartsWith("qn-local:2026-12-03-", uid, StringComparison.Ordinal);
            Assert.Equal("qn-local:2026-12-03-Team-Sync-周会", uid);

            // uid 里有冒号（文件名非法），落盘必须换成合法文件名；再按同一个 uid 删得掉。
            var files = await store.ListAsync("work");
            Assert.Single(files);
            Assert.EndsWith(".ics", files[0].Name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(":", files[0].Name);

            var events = await service.GetEventsAsync("work", At(2026, 12, 3), At(2026, 12, 4));
            Assert.Equal(uid, Assert.Single(events).Uid);

            Assert.True(await service.TryDeleteEventAsync("work", uid));
            Assert.Empty(await store.ListAsync("work"));
        }

        // ============================================================
        // 12) CalDtoFactory 产物能被服务接受并落盘
        // ============================================================
        [Fact]
        public async Task CalDtoFactory_Output_IsAcceptedAndPersisted()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            var dto = CalDtoFactory.CreateEvent(
                "factory-1", "来自工厂", Wall(2026, 12, 5, 14, 0), Wall(2026, 12, 5, 15, 0), false, "说明");

            var uid = await service.CreateEventAsync("work", dto);
            Assert.Equal("factory-1", uid);

            var actual = Assert.Single(await service.GetEventsAsync("work", At(2026, 12, 5), At(2026, 12, 6)));
            Assert.Equal("来自工厂", actual.Summary);
            Assert.Equal("说明", actual.Description);

            var stored = await store.ReadTextAsync(Assert.Single(await store.ListAsync("work")).Path);
            Assert.Contains("BEGIN:VCALENDAR", stored);
            Assert.Contains("BEGIN:VEVENT", stored);
            Assert.Contains("UID:factory-1", stored);
        }

        // ============================================================
        // 附加：坏 ics 不该让整月列表变空
        // ============================================================
        [Fact]
        public async Task GetEvents_SkipsBrokenIcsFile()
        {
            var store = this.NewStore();
            var service = new LocalCalService(store);

            await service.CreateEventAsync("work", CalDtoFactory.CreateEvent(
                "good", "好文件", Wall(2026, 12, 6, 9, 0), Wall(2026, 12, 6, 10, 0), false, null));
            await store.WriteTextAsync("work/broken.ics", "这不是一份 ics");

            var events = await service.GetEventsAsync("work", At(2026, 12, 6), At(2026, 12, 7));

            var actual = Assert.Single(events);
            Assert.Equal("好文件", actual.Summary);
        }

        // ============================================================
        // helpers
        // ============================================================

        /// <summary>本机墙钟时间 ⇒ 带本机偏移的时刻。</summary>
        protected static DateTimeOffset At(int year, int month, int day, int hour = 0, int minute = 0)
        {
            return CalDtoFactory.ToOffset(new DateTime(year, month, day, hour, minute, 0));
        }

        /// <summary>纯墙钟 DateTime（Kind=Unspecified），模拟界面传进来的值。</summary>
        protected static DateTime Wall(int year, int month, int day, int hour, int minute)
        {
            return new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
        }
    }
}
