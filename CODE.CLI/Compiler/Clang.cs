using System.Runtime.InteropServices;

namespace CODE.Compiler;

// Only the bind command loads libclang. Mirror the public clang-c/Index.h
// value types on supported 64-bit hosts. All cursors borrow their TU.
internal static class Clang
{
    [StructLayout(LayoutKind.Sequential)] internal struct Cursor { public int Kind,Data; public nint A,B,C; }
    [StructLayout(LayoutKind.Sequential)] internal struct CType { public int Kind; public nint A,B; }
    [StructLayout(LayoutKind.Sequential)] internal struct Text { public nint Data; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] internal struct Location { public nint A,B; public uint Offset; }
    [StructLayout(LayoutKind.Sequential)] internal struct Range { public nint A,B; public uint Start,End; }
    internal delegate uint Visitor(Cursor child,Cursor parent,nint data);
    const string Lib = "code.libclang";
    static Clang()
    {
        NativeLibrary.SetDllImportResolver(typeof(Clang).Assembly,(name,assembly,path) =>
        {
            if (name != Lib) return 0;
            if (Environment.GetEnvironmentVariable("CODE_LIBCLANG") is { Length: > 0 } file) return NativeLibrary.Load(file);
            foreach (var candidate in new[]{"libclang.dll","libclang.so","libclang-19.so.1","libclang.so.1"})
                if (NativeLibrary.TryLoad(candidate,out var handle)) return handle;
            throw new DllNotFoundException("Set CODE_LIBCLANG to the full path of libclang for codec bind.");
        });
    }
    internal static string String(Text text)
    {
        try { return Marshal.PtrToStringUTF8(clang_getCString(text)) ?? ""; }
        finally { clang_disposeString(text); }
    }
    internal static List<Cursor> Children(Cursor node)
    {
        var children = new List<Cursor>();
        clang_visitChildren(node,(child,_,_) => { children.Add(child); return 1; },0);
        return children;
    }
    [DllImport(Lib)] internal static extern nint clang_createIndex(int exclude,int diagnostics);
    [DllImport(Lib)] internal static extern void clang_disposeIndex(nint index);
    [DllImport(Lib)] internal static extern nint clang_parseTranslationUnit(nint index,[MarshalAs(UnmanagedType.LPUTF8Str)] string file,string[] args,int count,nint unsaved,uint length,uint options);
    [DllImport(Lib)] internal static extern void clang_disposeTranslationUnit(nint unit);
    [DllImport(Lib)] internal static extern Cursor clang_getTranslationUnitCursor(nint unit);
    [DllImport(Lib)] internal static extern uint clang_visitChildren(Cursor cursor,Visitor visitor,nint data);
    [DllImport(Lib)] internal static extern nint clang_getCString(Text text);
    [DllImport(Lib)] internal static extern void clang_disposeString(Text text);
    [DllImport(Lib)] internal static extern Text clang_getCursorSpelling(Cursor cursor);
    [DllImport(Lib)] internal static extern Text clang_getTypeSpelling(CType type);
    [DllImport(Lib)] internal static extern Location clang_getCursorLocation(Cursor cursor);
    [DllImport(Lib)] internal static extern int clang_Location_isFromMainFile(Location loc);
    [DllImport(Lib)] internal static extern int clang_Location_isInSystemHeader(Location loc);
    [DllImport(Lib)] internal static extern uint clang_isCursorDefinition(Cursor cursor);
    [DllImport(Lib)] internal static extern uint clang_Cursor_isBitField(Cursor cursor);
    [DllImport(Lib)] internal static extern int clang_getFieldDeclBitWidth(Cursor cursor);
    [DllImport(Lib)] internal static extern long clang_Cursor_getOffsetOfField(Cursor cursor);
    [DllImport(Lib)] internal static extern CType clang_getCursorType(Cursor cursor);
    [DllImport(Lib)] internal static extern CType clang_getCanonicalType(CType type);
    [DllImport(Lib)] internal static extern Cursor clang_getTypeDeclaration(CType type);
    [DllImport(Lib)] internal static extern CType clang_getPointeeType(CType type);
    [DllImport(Lib)] internal static extern CType clang_getTypedefDeclUnderlyingType(Cursor cursor);
    [DllImport(Lib)] internal static extern CType clang_getEnumDeclIntegerType(Cursor cursor);
    [DllImport(Lib)] internal static extern long clang_getEnumConstantDeclValue(Cursor cursor);
    [DllImport(Lib)] internal static extern CType clang_getArrayElementType(CType type);
    [DllImport(Lib)] internal static extern long clang_getArraySize(CType type);
    [DllImport(Lib)] internal static extern long clang_Type_getSizeOf(CType type);
    [DllImport(Lib)] internal static extern long clang_Type_getAlignOf(CType type);
    [DllImport(Lib)] internal static extern CType clang_getResultType(CType type);
    [DllImport(Lib)] internal static extern int clang_getNumArgTypes(CType type);
    [DllImport(Lib)] internal static extern CType clang_getArgType(CType type,uint index);
    [DllImport(Lib)] internal static extern uint clang_isFunctionTypeVariadic(CType type);
    [DllImport(Lib)] internal static extern uint clang_getFunctionTypeCallingConv(CType type);
    [DllImport(Lib)] internal static extern uint clang_getCursorLinkage(Cursor cursor);
    [DllImport(Lib)] internal static extern uint clang_getNumDiagnostics(nint unit);
    [DllImport(Lib)] internal static extern nint clang_getDiagnostic(nint unit,uint index);
    [DllImport(Lib)] internal static extern uint clang_getDiagnosticSeverity(nint diag);
    [DllImport(Lib)] internal static extern Text clang_formatDiagnostic(nint diag,uint options);
    [DllImport(Lib)] internal static extern void clang_disposeDiagnostic(nint diag);
    [DllImport(Lib)] internal static extern Range clang_getCursorExtent(Cursor cursor);
    [DllImport(Lib)] internal static extern void clang_tokenize(nint unit,Range range,out nint tokens,out uint count);
    [DllImport(Lib)] internal static extern Text clang_getTokenSpelling(nint unit,Token token);
    [DllImport(Lib)] internal static extern void clang_disposeTokens(nint unit,nint tokens,uint count);
    [StructLayout(LayoutKind.Sequential)] internal struct Token { public uint A,B,C,D; public nint Data; }
}
