using System;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace GUI
{
    /// The bundled pictures, each loaded once and shared by every row and combo item using it
    public static class Icons
    {
        private static Bitmap Load(string name) =>
            new(AssetLoader.Open(new Uri($"avares://MeiBrowser/icons/{name}")));

        public static Bitmap File { get; } = Load("file2.png");
        public static Bitmap Folder { get; } = Load("folder.png");
        public static Bitmap Genshin { get; } = Load("hk4e.png");
        public static Bitmap StarRail { get; } = Load("hkrpg.png");
        public static Bitmap Zenless { get; } = Load("nap.png");
        public static Bitmap Custom { get; } = Load("custom.png");
    }
}
