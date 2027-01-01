// net48 没有 IsExternalInit，而 C# 9+ 的 `init` 访问器要求编译器能解析这个类型。
// 本工程要构造 card1-caldav 的 CalendarEventDto（record + init），所以需要这一份 shim。
// 命名空间/类型名与 card1-caldav 的 Compatibility.cs 完全一致，仅本程序集内部可见。
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }
}
