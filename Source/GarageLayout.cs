using System;

namespace GT7Freecam
{
    // Per-process layout. Never take addresses from a directory name, cache or
    // update manifest. Default is the original layout for legacy test fixtures.
    internal struct GarageLayout
    {
        internal readonly bool Is20;
        internal GarageLayout(bool second) { Is20=second; }

        internal static GarageLayout Detect(ulong image, Func<ulong,ulong> read)
        {
            GarageLayout original=new GarageLayout(false), current=new GarageLayout(true);
            if(current.Matches(image,read)) return current;
            if(original.Matches(image,read)) return original;
            throw new InvalidOperationException("已找到 GT7，但当前游戏的车库相机接口与已适配版本不匹配。");
        }
        private bool Matches(ulong image,Func<ulong,ulong> read)
        {
            try {
                return read(image+Camera-16)==0 && read(image+CameraSecondary-16)==unchecked((ulong)-32L) &&
                    read(image+Camera+0x68)==image+View && read(image+CameraSecondary+0x10)==image+Projection &&
                    read(image+CameraSecondary+0x18)==image+SecondaryView;
            }
            catch (System.ComponentModel.Win32Exception) { return false; }
            catch (System.IO.IOException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
        internal bool SameTables(ulong image,ulong primary,ulong secondary)
        { return primary==image+Camera && secondary==image+CameraSecondary; }

        // Image-relative type and data addresses.
        internal ulong FaceImpl { get { return Is20 ? 0x5531880UL : 0x512B430UL; } }
        internal ulong SceneFace { get { return Is20 ? 0x55318B8UL : 0x512B468UL; } }
        internal ulong ChildList { get { return Is20 ? 0x57482F8UL : 0x5348538UL; } }
        internal ulong MenuManager { get { return Is20 ? 0x574BE70UL : 0x534C0B0UL; } }
        internal ulong RootWindow { get { return Is20 ? 0x5750770UL : 0x53509B0UL; } }
        internal ulong MenuUpdate { get { return Is20 ? 0x57589A8UL : 0x5358BE8UL; } }
        internal ulong PieChart { get { return Is20 ? 0x577A178UL : 0x537A3C8UL; } }
        internal ulong PieSeries { get { return Is20 ? 0x577A768UL : 0x537A9B8UL; } }
        internal ulong RenderContext { get { return Is20 ? 0x57884C8UL : 0x5388740UL; } }
        internal ulong StageManager { get { return Is20 ? 0x580DAE8UL : 0x5412908UL; } }
        internal ulong Camera { get { return Is20 ? 0x580F3C0UL : 0x54141E0UL; } }
        internal ulong CameraSecondary { get { return Is20 ? 0x580F470UL : 0x5414290UL; } }
        internal ulong CameraTertiary { get { return Is20 ? 0x580F4F0UL : 0x5414310UL; } }
        internal ulong CarComponent { get { return Is20 ? 0x580FC50UL : 0x5414A70UL; } }
        internal ulong Posture { get { return Is20 ? 0x5810840UL : 0x5415660UL; } }
        internal ulong CarEntity { get { return Is20 ? 0x5812BD8UL : 0x5417AB0UL; } }
        internal ulong NormalCamera { get { return Is20 ? 0x5812F80UL : 0x5417E58UL; } }
        internal ulong Stage { get { return Is20 ? 0x58147B0UL : 0x5419688UL; } }
        internal ulong EventQueue { get { return Is20 ? 0x5815D30UL : 0x541AC00UL; } }
        internal ulong VehicleBuffer { get { return Is20 ? 0x5817588UL : 0x541C458UL; } }
        internal ulong CarObject { get { return Is20 ? 0x5848030UL : 0x544D510UL; } }
        internal ulong CarStatus { get { return Is20 ? 0x593A970UL : 0x544E548UL; } }
        internal ulong Scheduler { get { return Is20 ? 0x58FCAF0UL : 0x54DA8C8UL; } }
        internal ulong ExposureSettings { get { return Is20 ? 0x5D1A760UL : 0x5916D40UL; } }
        internal ulong ExposureEntry { get { return Is20 ? 0xB1BC40UL : 0xAAF490UL; } }
        internal ulong MenuInstance { get { return Is20 ? 0x67B4A90UL : 0x62F7970UL; } }
        internal ulong CatalogProvider { get { return Is20 ? 0x6882AC8UL : 0x63CABB8UL; } }
        internal ulong CatalogDescriptors { get { return Is20 ? 0x6882AD0UL : 0x63CABC0UL; } }
        internal ulong CatalogReady { get { return Is20 ? 0x6882AE0UL : 0x63CABD0UL; } }
        internal ulong CatalogBegin { get { return Is20 ? 0x6C65798UL : 0x63CBFA8UL; } }
        internal ulong CatalogEnd { get { return Is20 ? 0x6C657A0UL : 0x63CBFB0UL; } }
        internal ulong CatalogReader { get { return Is20 ? 0x21238A0UL : 0x23F9040UL; } }
        internal ulong WingReader { get { return Is20 ? 0x2254270UL : 0x252B7F0UL; } }
        internal ulong WingReaderNext { get { return Is20 ? 0x22542A0UL : 0x252B820UL; } }
        internal ulong BufferReader { get { return Is20 ? 0x1F9A5E0UL : 0x21A8CE0UL; } }
        internal ulong ObjectReader { get { return Is20 ? 0x6346E0UL : 0x5DE4F0UL; } }
        internal ulong View { get { return Is20 ? 0x1E9F390UL : 0x20B0080UL; } }
        internal ulong SecondaryView { get { return Is20 ? 0x1E9F5F0UL : 0x20B02E0UL; } }
        internal ulong Projection { get { return Is20 ? 0x24D2530UL : 0x27782E0UL; } }

        // Field offsets within the selected vehicle and render parameters.
        internal ulong LampScale { get { return Is20 ? 0x4EB0UL : 0x4DE0UL; } }
        internal ulong MainOverride { get { return Is20 ? 0x6C31UL : 0x6C51UL; } }
        internal ulong GearOverride { get { return Is20 ? 0x6C32UL : 0x6C52UL; } }
        internal ulong SignalOverride { get { return Is20 ? 0x6C35UL : 0x6C55UL; } }
        internal ulong FlashOverride { get { return Is20 ? 0x6C36UL : 0x6C56UL; } }
        internal ulong Rank { get { return Is20 ? 0x7D28UL : 0x7D48UL; } }
        internal ulong VehicleIndex { get { return Is20 ? 0x6D34UL : 0x6D54UL; } }
        internal ulong WingSlot { get { return Is20 ? 0x1F0UL : 0x1E0UL; } }
        internal ulong WingSlotNext { get { return Is20 ? 0x1F8UL : 0x1E8UL; } }

        internal const ulong Project20 = 0x574DBA0UL;
        internal ulong SceneLink { get { return Is20 ? 0x4E0UL : 0x4F0UL; } }
        internal ulong VisibilityFlags { get { return Is20 ? 0x240UL : 0x24CUL; } }
        internal int WidgetProject { get { return Is20 ? 0x80 : 0x30; } }
        internal int WidgetContext { get { return Is20 ? 0x78 : 0x80; } }
        internal int WidgetList { get { return Is20 ? 0x98 : 0xA0; } }
        internal int WidgetParent { get { return Is20 ? 0xA0 : 0xA8; } }
        internal int WidgetPrevious { get { return Is20 ? 0xA8 : 0xB0; } }
        internal int WidgetNext { get { return Is20 ? 0xB0 : 0xB8; } }
        internal int WidgetChildren { get { return Is20 ? 0x170 : 0x178; } }

        // Classify menu widgets by the same logical IDs in both builds.
        // Never accept an old widget table in a 2.0 session.
        internal ulong WidgetId(ulong rva)
        {
            if(!Is20) return rva;
            switch(rva)
            {
                case 0x5746C98: return 0x5346ED8;
                case 0x5747D18: return 0x5347F58;
                case 0x574A090: return 0x534A2D0;
                case 0x5750770: return 0x53509B0;
                case 0x5778548: return 0x5378788;
                case 0x576B658: return 0x536B898;
                case 0x576CC38: return 0x536CE78;
                case 0x57517A0: return 0x53519E0;
                case 0x5785028: return 0x5385288;
                case 0x5774FB0: return 0x53751F0;
                case 0x577A178: return 0x537A3C8;
                case 0x5753188: return 0x53533C8;
                case 0x55318B8: return 0x512B468;
                default: return 0;
            }
        }
    }
}
