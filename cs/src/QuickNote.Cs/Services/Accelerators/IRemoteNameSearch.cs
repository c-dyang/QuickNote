// ============================================================
// QuickNote.Cs · 可插拔远端检索加速层（卡Z）—— 契约冻结，逐字对齐定稿文档第四节
//
//   root：本次搜索根（相对远端根的路径，空串 = 根本身）。
//   取消必须先抛 OperationCanceledException —— 这一条不受「不抛异常」约束。
//
// 四条硬约定：
//   1. 结果与状态绑定在同一次调用（不得用 LastError / LastElapsedMs 这类可变字段：
//      连续搜索 A、B 时 A 的迟到写入会覆盖 B）。
//   2. 普通网络 / 认证 / API 错误一律转成 Error；OperationCanceledException 原样抛出。
//   3. RelativePath 与 FileEntry.Path 同格式（正斜杠、无前导 /），合并层据此去重。
//   4. 无探测、无自动启用：Error 只用于设置页展示「上次调用：失败（…）」。
// ============================================================

using System.Threading;
using System.Threading.Tasks;

namespace QuickNote.Cs.Services.Accelerators
{
    /// <summary>远端文件名检索的一个加速后端。实现只追加命中，不影响主结果集与排序。</summary>
    public interface IRemoteNameSearch
    {
        /// <summary>"nas-filestation"；以后 "qnap-search" / "nextcloud-search"。</summary>
        string Id { get; }

        string DisplayName { get; }

        string Describe { get; }

        /// <summary>
        /// root：本次搜索根（相对远端根的路径，空串 = 根本身）。
        /// 取消必须先抛 OperationCanceledException —— 这一条不受「不抛异常」约束。
        /// </summary>
        Task<RemoteNameSearchResult> SearchAsync(string root, string keyword, int limit, CancellationToken ct);
    }

    /// <summary>一次调用的结果 + 状态（状态随返回值走，不做跨调用的可变字段）。</summary>
    public sealed record RemoteNameSearchResult(
        RemoteNameHit[] Hits,
        bool IsComplete,     // false = 部分结果（task 消失 / 超时前拿到的部分）
        string Error,        // 正常为 null；失败非空，但绝不抛
        long ElapsedMs);

    /// <summary>一条命中。RelativePath 与 FileEntry.Path 同格式（正斜杠、无前导 /）。</summary>
    public sealed record RemoteNameHit(string RelativePath, bool IsDirectory, string SourceId);
}
