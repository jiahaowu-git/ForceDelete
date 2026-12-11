using System;
using System.Runtime.InteropServices;

namespace ForceDelete
{
    /// <summary>本工具会分支处理的 NTSTATUS 值。</summary>
    internal static class NtStatus
    {
        public const uint Success = 0x00000000;
        public const uint InfoLengthMismatch = 0xC0000004;
        public const uint BufferTooSmall = 0xC0000023;
        public const uint BufferOverflow = 0x80000005;
        public const uint InvalidParameter = 0xC000000D;
        public const uint AccessDenied = 0xC0000022;
        public const uint SharingViolation = 0xC0000043;
        public const uint DirectoryNotEmpty = 0xC0000101;
        public const uint CannotDelete = 0xC0000121;
    }

    internal static class Win32Error
    {
        public const int FileNotFound = 2;
        public const int AccessDenied = 5;
        public const int SharingViolation = 32;
        public const int NotAllAssigned = 1300;
    }

    /// <summary>SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX（SystemExtendedHandleInformation）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemHandleEntry
    {
        public IntPtr Object;
        public IntPtr ProcessId;
        public IntPtr HandleValue;
        public uint GrantedAccess;
        public ushort CreatorBackTraceIndex;
        public ushort ObjectTypeIndex;
        public uint HandleAttributes;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct IoStatusBlock
    {
        public IntPtr Status;
        public IntPtr Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileDispositionInformationEx
    {
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessProtectionInformation
    {
        public byte Level;
        public byte Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct Win32FindData
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint Reserved0;
        public uint Reserved1;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string FileName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string AlternateFileName;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public Luid Luid;
        public uint Attributes;
    }

    internal static class Native
    {
        // ---- 信息类 ----
        public const int SystemExtendedHandleInformation = 64;
        public const int ProcessProtectionInformation = 61;
        public const int FileDispositionInformationEx = 64;
        public const int FileDispositionInformation = 13;

        // ---- FILE_DISPOSITION_INFORMATION_EX.Flags ----
        public const uint DispositionDelete = 0x00000001;
        public const uint DispositionPosixSemantics = 0x00000002;
        public const uint DispositionIgnoreReadonly = 0x00000010;

        // ---- 访问权限 / 共享模式 ----
        public const uint Delete = 0x00010000;
        public const uint Synchronize = 0x00100000;
        public const uint GenericWrite = 0x40000000;
        public const uint ShareReadWrite = 0x00000003;
        public const uint ShareAll = 0x00000007;
        public const uint OpenExisting = 3;
        public const uint FileFlagBackupSemantics = 0x02000000;
        public const uint FileFlagOpenReparsePoint = 0x00200000;
        public const uint MoveFileDelayUntilReboot = 0x00000004;

        public const uint ProcessDupHandle = 0x0040;
        public const uint ProcessQueryLimitedInformation = 0x1000;
        public const uint DuplicateCloseSource = 0x0001;
        public const uint DuplicateSameAccess = 0x0002;

        public const uint FileTypeDisk = 0x0001;
        public const uint FileTypeChar = 0x0002;

        public const uint StdOutputHandle = 0xFFFFFFF5;
        public const uint AttachParentProcess = 0xFFFFFFFF;

        public const uint TokenAdjustPrivileges = 0x0020;
        public const uint TokenQuery = 0x0008;
        public const uint SePrivilegeEnabled = 0x0002;

        public const uint FileAttributeDirectory = 0x0010;
        public const uint FileAttributeReparsePoint = 0x0400;
        public const uint InvalidFileAttributes = 0xFFFFFFFF;

        // ---- MessageBox ----
        public const uint MbOk = 0x00000000;
        public const uint MbYesNoCancel = 0x00000003;
        public const uint MbYesNo = 0x00000004;
        public const uint MbIconError = 0x00000010;
        public const uint MbIconQuestion = 0x00000020;
        public const uint MbIconInfo = 0x00000040;
        public const int IdCancel = 2;
        public const int IdYes = 6;
        public const int IdNo = 7;

        // ---- ntdll ----
        [DllImport("ntdll.dll")]
        public static extern uint NtQuerySystemInformation(int infoClass, IntPtr buffer, int bufferLength, out int returnLength);

        [DllImport("ntdll.dll")]
        public static extern uint NtSetInformationFile(IntPtr file, out IoStatusBlock ioStatus, ref FileDispositionInformationEx info, int infoLength, int infoClass);

        [DllImport("ntdll.dll")]
        public static extern uint NtSetInformationFileRaw(IntPtr file, out IoStatusBlock ioStatus, IntPtr info, int infoLength, int infoClass);

        [DllImport("ntdll.dll")]
        public static extern uint NtQueryInformationProcess(IntPtr process, int infoClass, ref ProcessProtectionInformation info, int infoLength, out int returnLength);

        // ---- kernel32 ----
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr sourceHandle, IntPtr targetProcess, out IntPtr targetHandle, uint access, bool inherit, uint options);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint GetFileType(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetFileInformationByHandle(IntPtr handle, out ByHandleFileInformation info);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern int GetFinalPathNameByHandleW(IntPtr handle, char[] buffer, int length, uint flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool MoveFileExW(string existing, string newName, uint flags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern uint GetFileAttributesW(string path);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr FindFirstFileW(string fileName, out Win32FindData findData);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool FindNextFileW(IntPtr findFile, out Win32FindData findData);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool FindClose(IntPtr findFile);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetStdHandle(uint stdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool AttachConsole(uint processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool WriteConsoleW(IntPtr console, string text, int length, out int written, IntPtr reserved);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, char[] exeName, ref int size);

        // ---- advapi32 ----
        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool LookupPrivilegeValueW(string system, string name, out Luid luid);

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges newState, int bufferLength, IntPtr previousState, IntPtr returnLength);

        // ---- user32 ----
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
    }
}
