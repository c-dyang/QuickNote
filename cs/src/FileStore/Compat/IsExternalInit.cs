// net48 / netstandard2.0 的 BCL 里没有 IsExternalInit，而 record 的 init 访问器需要它。
// 这个类型只在本程序集内部可见，不会影响使用方。
#if !NET5_0_OR_GREATER
namespace System.Runtime.CompilerServices;

internal static class IsExternalInit
{
}
#endif
