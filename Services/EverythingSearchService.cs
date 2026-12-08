using System.Runtime.InteropServices;
using System.Text;
using Jiyong.Spike.Models;

namespace Jiyong.Spike.Services;

public sealed class EverythingSearchService
{
    private const uint RequestFileName = 0x00000001;
    private const uint RequestPath = 0x00000002;
    private const uint RequestFullPath = 0x00000004;
    private const uint RequestSize = 0x00000010;
    private const uint RequestDateModified = 0x00000040;
    private const int MaxPathLength = 32768;
    private static readonly TimeSpan DatabaseReadyTimeout = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _queryLock = new(1, 1);
    private readonly EverythingRuntimeService _runtimeService;

    public EverythingSearchService()
        : this(EverythingRuntimeService.Shared)
    {
    }

    internal EverythingSearchService(EverythingRuntimeService runtimeService)
    {
        _runtimeService = runtimeService;
    }

    public async Task<IReadOnlyList<EverythingSearchResult>> SearchAsync(
        string query,
        EverythingSettings settings,
        CancellationToken cancellationToken)
    {
        var normalizedQuery = query.Trim();
        if (normalizedQuery.Length == 0)
        {
            return [];
        }

        await _runtimeService.EnsureRunningAsync(cancellationToken);

        await _queryLock.WaitAsync(cancellationToken);
        try
        {
            await WaitForDatabaseReadyAsync(cancellationToken);
            return await Task.Run(
                () => SearchCore(normalizedQuery, settings),
                cancellationToken);
        }
        catch (DllNotFoundException error)
        {
            throw new EverythingUnavailableException(
                "未找到 Everything SDK 组件，请重新安装即用。",
                error);
        }
        catch (BadImageFormatException error)
        {
            throw new EverythingUnavailableException(
                "Everything SDK 与当前系统架构不匹配。",
                error);
        }
        finally
        {
            _queryLock.Release();
        }
    }

    private static async Task WaitForDatabaseReadyAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + DatabaseReadyTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (NativeMethods.Everything_IsDBLoaded())
            {
                return;
            }

            await Task.Delay(100, cancellationToken);
        }

        throw new EverythingIndexingException(
            "首次使用正在建立本机文件索引，请稍后重试。索引只保存在当前电脑，不会上传文件内容。");
    }

    private static IReadOnlyList<EverythingSearchResult> SearchCore(
        string query,
        EverythingSettings settings)
    {
        NativeMethods.Everything_Reset();
        try
        {
            NativeMethods.Everything_SetSearchW(query);
            NativeMethods.Everything_SetMatchPath(settings.MatchPath);
            NativeMethods.Everything_SetMatchCase(settings.MatchCase);
            NativeMethods.Everything_SetMatchWholeWord(settings.MatchWholeWord);
            NativeMethods.Everything_SetRegex(false);
            NativeMethods.Everything_SetMax((uint)Math.Clamp(settings.MaxResults, 1, 200));
            NativeMethods.Everything_SetOffset(0);
            NativeMethods.Everything_SetRequestFlags(
                RequestFileName
                | RequestPath
                | RequestFullPath
                | RequestSize
                | RequestDateModified);

            if (!NativeMethods.Everything_QueryW(true))
            {
                var errorCode = NativeMethods.Everything_GetLastError();
                throw new EverythingUnavailableException(
                    errorCode == 2
                        ? "即用内置文件搜索组件尚未就绪，请稍后重试；若问题持续，请重新安装即用。"
                        : $"Everything 查询失败，错误码：{errorCode}。",
                    errorCode);
            }

            var resultCount = NativeMethods.Everything_GetNumResults();
            var results = new List<EverythingSearchResult>((int)resultCount);
            var fullPathBuilder = new StringBuilder(MaxPathLength);
            for (uint index = 0; index < resultCount; index++)
            {
                fullPathBuilder.Clear();
                NativeMethods.Everything_GetResultFullPathNameW(
                    index,
                    fullPathBuilder,
                    (uint)fullPathBuilder.Capacity);
                var fullPath = fullPathBuilder.ToString();
                if (string.IsNullOrWhiteSpace(fullPath))
                {
                    continue;
                }

                var isDirectory = NativeMethods.Everything_IsFolderResult(index);
                long? size = null;
                if (!isDirectory
                    && NativeMethods.Everything_GetResultSize(index, out var nativeSize))
                {
                    size = nativeSize;
                }

                DateTime? modifiedTime = null;
                if (NativeMethods.Everything_GetResultDateModified(index, out var fileTime)
                    && fileTime > 0)
                {
                    try
                    {
                        modifiedTime = DateTime.FromFileTime(fileTime);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        modifiedTime = null;
                    }
                }

                var trimmedPath = fullPath.TrimEnd(Path.DirectorySeparatorChar);
                var name = Path.GetFileName(trimmedPath);
                if (string.IsNullOrEmpty(name))
                {
                    name = trimmedPath;
                }

                results.Add(new EverythingSearchResult
                {
                    Name = name,
                    FullPath = fullPath,
                    PathDisplay = isDirectory
                        ? fullPath
                        : Path.GetDirectoryName(fullPath) ?? fullPath,
                    IsDirectory = isDirectory,
                    Size = size,
                    ModifiedTime = modifiedTime
                });
            }

            return results;
        }
        finally
        {
            NativeMethods.Everything_Reset();
        }
    }

    private static class NativeMethods
    {
        private const string DllName = "Everything64.dll";

        [DllImport(DllName, CharSet = CharSet.Unicode)]
        internal static extern uint Everything_SetSearchW(string searchString);

        [DllImport(DllName)]
        internal static extern void Everything_SetMatchPath([MarshalAs(UnmanagedType.Bool)] bool enable);

        [DllImport(DllName)]
        internal static extern void Everything_SetMatchCase([MarshalAs(UnmanagedType.Bool)] bool enable);

        [DllImport(DllName)]
        internal static extern void Everything_SetMatchWholeWord([MarshalAs(UnmanagedType.Bool)] bool enable);

        [DllImport(DllName)]
        internal static extern void Everything_SetRegex([MarshalAs(UnmanagedType.Bool)] bool enable);

        [DllImport(DllName)]
        internal static extern void Everything_SetMax(uint maxResults);

        [DllImport(DllName)]
        internal static extern void Everything_SetOffset(uint offset);

        [DllImport(DllName)]
        internal static extern void Everything_SetRequestFlags(uint requestFlags);

        [DllImport(DllName, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool Everything_QueryW([MarshalAs(UnmanagedType.Bool)] bool wait);

        [DllImport(DllName)]
        internal static extern uint Everything_GetLastError();

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool Everything_IsDBLoaded();

        [DllImport(DllName)]
        internal static extern uint Everything_GetNumResults();

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool Everything_IsFolderResult(uint index);

        [DllImport(DllName, CharSet = CharSet.Unicode)]
        internal static extern uint Everything_GetResultFullPathNameW(
            uint index,
            StringBuilder buffer,
            uint maxCount);

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool Everything_GetResultSize(uint index, out long size);

        [DllImport(DllName)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool Everything_GetResultDateModified(uint index, out long fileTime);

        [DllImport(DllName)]
        internal static extern void Everything_Reset();
    }
}

public sealed class EverythingIndexingException : Exception
{
    public EverythingIndexingException(string message)
        : base(message)
    {
    }
}

public sealed class EverythingUnavailableException : Exception
{
    public EverythingUnavailableException(string message, uint errorCode)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public EverythingUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public uint? ErrorCode { get; }
}
