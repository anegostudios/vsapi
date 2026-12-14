using System.IO.MemoryMappedFiles;
using OpenTK.Windowing.Desktop;
using Vintagestory.API.Client;
using Vintagestory.API.MathTools;

#nullable disable annotations

namespace Vintagestory.API.Common
{
    /// <summary>
    /// The platform interface for various controls.  Used by the game to handle various properties.
    /// </summary>
    public interface IXPlatformInterface
    {
        bool ConfirmMessageBox(string title, string text);

        public GameWindow Window { get; set; }

        void SetClipboardText(string text);

        string GetClipboardText();

        void ShowMessageBox(string title, string text);

        Size2i GetScreenSize();

        IAviWriter GetAviWriter(int recordingBufferSize, double framerate, string codeccode);
        AvailableCodec[] AvailableCodecs();

        void MoveFileToRecyclebin(string filepath);

        /// <summary>
        /// Total disk space in bytes
        /// </summary>
        /// <param name="filepath"></param>
        /// <returns></returns>
        long GetFreeDiskSpace(string filepath);

        /// <summary>
        /// Total system ram in bytes
        /// </summary>
        /// <returns></returns>
        long GetRamCapacity();

        MemoryMappedFile CreateOrOpenMemoryMappedFile(string name, long size);

        string GetCpuInfo();

        void FocusWindow();

        #nullable enable annotations
        void OpenWithDefaultWebBrowser(string url);
        void OpenWithDefaultSchemaHandler(string uri);
    }
}
