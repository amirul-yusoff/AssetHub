namespace AssetHub
{
    // =====================================================================
    //  Cleanup.cs  -  temporary files of the logged-in user (Maintenance page)
    //
    //  Only this folder:  C:\Users\<user>\AppData\Local\Temp
    //  Only OLD files  :  not created or changed in the last MinAgeDays days
    //                     (7 = same as Windows Disk Cleanup)
    //  Files in use are skipped. Links to other folders are never followed.
    // =====================================================================
    public class Cleanup
    {
        public const int MinAgeDays = 7;

        public long Bytes { get; private set; }      // size found / deleted
        public int  Files { get; private set; }      // files found / deleted
        public int  Skipped { get; private set; }    // could not be deleted (in use)

        public static string TempFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");

        /// <summary>delete = false: only count. delete = true: delete.</summary>
        public static Cleanup Run(string folder, bool delete)
        {
            var c = new Cleanup();
            var root = new DirectoryInfo(folder);
            if (root.Exists) c.Walk(root, delete, DateTime.Now.AddDays(-MinAgeDays), true);
            return c;
        }

        private void Walk(DirectoryInfo dir, bool delete, DateTime limit, bool isRoot)
        {
            FileInfo[] files; DirectoryInfo[] folders;
            try { files = dir.GetFiles(); folders = dir.GetDirectories(); }
            catch { return; }   // no permission

            foreach (var f in files)
            {
                try
                {
                    if (f.CreationTime > limit || f.LastWriteTime > limit) continue;
                    long size = f.Length;
                    if (delete)
                    {
                        if (f.IsReadOnly) f.IsReadOnly = false;
                        f.Delete();
                    }
                    Bytes += size;
                    Files++;
                }
                catch { Skipped++; }
            }

            foreach (var d in folders)
            {
                if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue;   // link to another folder
                if (isRoot && d.Name.Equals(".net", StringComparison.OrdinalIgnoreCase)) continue;   // used by AssetHub itself
                bool old = d.CreationTime <= limit && d.LastWriteTime <= limit;    // read before its files are deleted
                Walk(d, delete, limit, false);
                if (delete && old)
                    try { d.Delete(); } catch { }   // only works when the folder is empty
            }
        }

        public static string Size(long bytes) =>
            bytes >= 1073741824 ? $"{bytes / 1073741824.0:0.0} GB" : $"{bytes / 1048576.0:0} MB";
    }
}
