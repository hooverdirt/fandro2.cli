using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FandroSearch.Finders.Finding {
    public class FileFinder {
        private string startFolder = "";
        private List<String> startFolders = new List<String>();
        private string fileMask = "*";
        private string folderMask = "*";
        private EnumerationOptions? folderOptions = null;
        private EnumerationOptions? fileOptions = null;
        private bool recurse = false;
        private bool includeHidden = false;
        private bool cancelProcessing = false;


        /// <summary>
        /// 
        /// </summary>
        private void setDefaultFolderOptions() {
            folderOptions = new EnumerationOptions {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = true
            };
        }

        /// <summary>
        /// 
        /// </summary>
        private void setDefaultFileOptions() {
            fileOptions = new EnumerationOptions {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true
            };
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="mask"></param>
        private void setFileMask(string mask) {
            fileMask = mask;
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="mask"></param>
        private void setFoldermask(string mask) {
            folderMask = mask;
        }

        /// <summary>
        /// 
        /// </summary>
        private void doExecute() {
            // every folder with its real location, so without any links in the path
            Queue<(DirectoryInfo Directory, string RealPath)> directories = new Queue<(DirectoryInfo Directory, string RealPath)>();

            // Folders that were found before, by their real location. A link can lead back to a
            // folder above it, and without this the search would go around in circles.
            HashSet<string> visited = new HashSet<string>(
                OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

            // a list may end with ';' or have spaces around its folders
            string[] folders = this.startFolder.Contains(';')
                ? this.startFolder.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : new string[] { this.startFolder };

            foreach (string t in folders) {
                if (Directory.Exists(t)) {
                    string realPath = getRealPath(t);

                    if (visited.Add(realPath)) {
                        directories.Enqueue((new DirectoryInfo(t), realPath));
                    }
                }
                else {
                    // report it, but still search the other folders
                    ErrorOccurred?.Invoke(this, new FileFinderErrorEventArgs("Folder not found: " + t, t));
                }
            }

            IEnumerable<DirectoryInfo>? subdirectories = null;
            while (directories.Count > 0 && !cancelProcessing) {
                (DirectoryInfo currentdir, string currentRealPath) = directories.Dequeue();

                if (this.FolderProcessingEvent != null) {
                    FolderProcessingEventArgs args = new FolderProcessingEventArgs(currentdir);
                    this.FolderProcessingEvent(this, args);

                    if (args.Cancelled) {
                        cancelProcessing = true;
                        break;
                    }
                }

                try {
                    if (recurse) {
                        subdirectories = currentdir.EnumerateDirectories(this.folderMask,
                            new EnumerationOptions {
                                RecurseSubdirectories = false,
                                IgnoreInaccessible = true,
                                AttributesToSkip = this.getAttributesToSkip()
                            });
                    }

                    IEnumerable<FileInfo> files = currentdir.EnumerateFiles(fileMask, fileOptions ?? new EnumerationOptions());

                    foreach (FileInfo file in files) {
                        if (FileFoundEvent != null) {
                            FileFoundEventArgs arg = new FileFoundEventArgs(file);
                            FileFoundEvent(this, arg);

                            if (arg.Cancelled) {
                                cancelProcessing = true;
                                break;
                            }
                        }
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException) {
                    FileFinderErrorEventArgs errorArgs = new FileFinderErrorEventArgs(e.Message, currentdir.FullName);
                    ErrorOccurred?.Invoke(this, errorArgs);
                    continue;
                }

                // if subdirectories has no results AND we do recursion...
                if (subdirectories != null && recurse && !cancelProcessing) {
                    // add directories
                    foreach (DirectoryInfo subdir in subdirectories) {
                        string realPath = isLink(subdir)
                            ? getRealPath(subdir.FullName) : Path.Combine(currentRealPath, subdir.Name);

                        if (visited.Add(realPath)) {
                            directories.Enqueue((subdir, realPath));
                        }

                        if (cancelProcessing) {
                            break;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Files and folders of the system are always skipped, hidden ones unless they are asked for.
        /// </summary>
        private FileAttributes getAttributesToSkip() {
            return this.includeHidden ? FileAttributes.System : FileAttributes.System | FileAttributes.Hidden;
        }

        /// <summary>
        /// A symbolic link or a junction. Other special folders, such as those of OneDrive, are
        /// marked in the same way, but don't lead to another place.
        /// </summary>
        private static bool isLink(DirectoryInfo directory) {
            return directory.Attributes.HasFlag(FileAttributes.ReparsePoint) && directory.LinkTarget != null;
        }

        /// <summary>
        /// The location of a folder after following every link in its path.
        /// </summary>
        private static string getRealPath(string path) {
            string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

            try {
                // a link can lead to a path with links in it, but not endlessly
                for (int i = 0; i < 40; i++) {
                    string? next = followFirstLink(fullPath);

                    if (next == null) {
                        break;
                    }

                    fullPath = next;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                // a link that can't be read: use the path as far as it is known
            }

            return fullPath;
        }

        /// <summary>
        /// Replaces the first link in a path by the place it leads to, or returns null without links.
        /// </summary>
        private static string? followFirstLink(string fullPath) {
            string current = Path.GetPathRoot(fullPath) ?? String.Empty;
            string[] names = fullPath.Substring(current.Length).Split(
                new char[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

            for (int i = 0; i < names.Length; i++) {
                current = Path.Combine(current, names[i]);
                FileSystemInfo? target = new DirectoryInfo(current).ResolveLinkTarget(false);

                if (target != null) {
                    string rest = Path.Combine(names.Skip(i + 1).ToArray());
                    return Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(target.FullName, rest)));
                }
            }

            return null;
        }

        /// <summary>
        /// 
        /// </summary>
        public FileFinder() {
            setDefaultFolderOptions();
            setDefaultFileOptions();
            setFoldermask("*");
            setFileMask("*");
        }


        /// <summary>
        /// 
        /// </summary>
        public string FolderMask {
            get { return folderMask; }
            set { folderMask = value; }
        }

        /// <summary>
        /// 
        /// </summary>
        public string FileMask {
            get { return fileMask; }
            set { fileMask = value; }
        }

        /// <summary>
        /// 
        /// </summary>
        public string TargetFolder {
            get { return startFolder; }
            set { startFolder = value; }
        }

        /// <summary>
        /// 
        /// </summary>
        public bool Recursive {
            get { return recurse; }
            set { recurse = value; }
        }

        /// <summary>
        /// Whether to search hidden files and folders too. On macOS and Linux those are the ones
        /// with a name that starts with a dot.
        /// </summary>
        public bool IncludeHidden {
            get { return this.includeHidden; }
            set {
                this.includeHidden = value;

                if (this.fileOptions != null) {
                    this.fileOptions.AttributesToSkip = this.getAttributesToSkip();
                }
            }
        }


        /// <summary>
        /// 
        /// </summary>
        public void Execute() {
            doExecute();
        }


        /// <summary>
        /// 
        /// </summary>
        public EnumerationOptions? FolderOptions {
            get { return folderOptions; }
            set { folderOptions = value; }
        }

        /// <summary>
        /// 
        /// </summary>
        public EnumerationOptions? FileOptions {
            get { return fileOptions; }
            set { fileOptions = value; }
        }


        /// <summary>
        /// 
        /// </summary>
        public event EventHandler<FileFoundEventArgs>? FileFoundEvent;
        
        public event EventHandler<FolderProcessingEventArgs>? FolderProcessingEvent;

        public event EventHandler<FileFinderErrorEventArgs>? ErrorOccurred;


        /// <summary>
        /// 
        /// </summary>
        /// <param name="e"></param>
        public virtual void OnFileFound(FileFoundEventArgs e) {
            EventHandler<FileFoundEventArgs>? handler = FileFoundEvent;
            if (handler != null) {
                handler(this, e);
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="e"></param>
        public virtual void OnFolderProcessing(FolderProcessingEventArgs e) {
            EventHandler<FolderProcessingEventArgs>? handler = FolderProcessingEvent;
            if (handler!= null) {
                handler(this, e);
            }
        }
    }
}
