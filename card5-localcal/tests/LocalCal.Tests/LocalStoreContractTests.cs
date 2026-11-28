using System;
using System.Collections.Generic;
using System.IO;
using FileStore;
using FileStore.Local;

namespace LocalCal.Tests
{
    /// <summary>契约用例跑在真实文件系统上（临时目录，不用 WebDAV）。</summary>
    public sealed class LocalStoreContractTests : CalendarContractTests
    {
        private readonly List<string> roots = new List<string>();

        protected override IFileStore NewStore()
        {
            var root = Path.Combine(Path.GetTempPath(), "localcal-tests", Guid.NewGuid().ToString("N"));
            this.roots.Add(root);
            return new LocalFileStore(root);
        }

        protected override void Cleanup()
        {
            for (var i = 0; i < this.roots.Count; i++)
            {
                try
                {
                    if (Directory.Exists(this.roots[i]))
                    {
                        Directory.Delete(this.roots[i], true);
                    }
                }
                catch (IOException)
                {
                    // 临时目录删不掉不该让用例失败。
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
