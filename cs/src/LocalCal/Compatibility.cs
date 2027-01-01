// net48 没有 IsExternalInit，而 C# 编译器给 `init` 访问器生成 modreq 时需要它。
// CalDavService.dll 自带的那份是 internal，跨程序集用不到，所以本工程自带一份。
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }
}
