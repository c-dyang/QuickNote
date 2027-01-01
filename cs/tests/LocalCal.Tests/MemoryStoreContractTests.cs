using FileStore;

namespace LocalCal.Tests
{
    /// <summary>
    /// 同一套契约用例跑在内存实现上：两者都过 ⇒ 服务没有偷偷依赖本地路径/绝对路径，
    /// WebDAV 后端可以直接复用（真实 WebDAV 留给集成卡）。
    /// </summary>
    public sealed class MemoryStoreContractTests : CalendarContractTests
    {
        protected override IFileStore NewStore()
        {
            return new MemoryFileStore();
        }
    }
}
