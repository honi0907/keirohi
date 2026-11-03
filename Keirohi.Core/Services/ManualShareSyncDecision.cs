namespace Keirohi_App.Services;

public enum ManualShareSyncResolution
{
    Upload,
    Download,
    ConflictBothChanged,
    AlreadyUpToDate,
}

public static class ManualShareSyncDecision
{
    /// <param name="remoteSha1">リモートにファイルが無いときは null（Drive は md5、値は指紋として比較）。</param>
    public static ManualShareSyncResolution Resolve(
        string currentLocalContentHash,
        string? lastSyncedLocalContentHash,
        string? remoteSha1,
        string? lastSyncedRemoteSha1)
    {
        var localDirty = lastSyncedLocalContentHash is null
            || !string.Equals(lastSyncedLocalContentHash, currentLocalContentHash, StringComparison.Ordinal);

        var remoteExists = !string.IsNullOrEmpty(remoteSha1);
        var remoteDirty = remoteExists
            && (lastSyncedRemoteSha1 is null
                || !string.Equals(lastSyncedRemoteSha1, remoteSha1, StringComparison.OrdinalIgnoreCase));

        if (!remoteExists)
        {
            return localDirty ? ManualShareSyncResolution.Upload : ManualShareSyncResolution.AlreadyUpToDate;
        }

        if (localDirty && remoteDirty)
        {
            return ManualShareSyncResolution.ConflictBothChanged;
        }

        if (remoteDirty)
        {
            return ManualShareSyncResolution.Download;
        }

        if (localDirty)
        {
            return ManualShareSyncResolution.Upload;
        }

        return ManualShareSyncResolution.AlreadyUpToDate;
    }
}
