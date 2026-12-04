using System.Drawing;

namespace AIBackup {
internal static class Slate {
    internal static bool Dark;
    static Color Tone(int light,int dark){return Color.FromArgb(unchecked((int)0xff000000)|(Dark?dark:light));}
    internal static Color Shell {get{return Tone(0xe3e2da,0x1f1f1f);}}
    internal static Color ShellLight {get{return Tone(0xecebe5,0x1f1f1f);}}
    internal static Color Face {get{return Tone(0xf3f2eb,0x222222);}}
    internal static Color FaceLight {get{return Tone(0xf9f8f2,0x222222);}}
    internal static Color Primary {get{return Tone(0x424440,0x1d1d1d);}}
    internal static Color PrimaryLight {get{return Tone(0x565853,0x212121);}}
    internal static Color KeyTop {get{return Tone(0x303538,0x1d1d1d);}}
    internal static Color KeyBottom {get{return Tone(0x25292c,0x191919);}}
    internal static Color SecondaryKeyTop {get{return Tone(0xf1f0ec,0x303030);}}
    internal static Color SecondaryKeyBottom {get{return Tone(0xd8d7d2,0x2c2c2c);}}
    internal static Color Ink {get{return Tone(0x25282c,0xf3f3f3);}}
    internal static Color Muted {get{return Tone(0x565954,0xc1c1c1);}}
    internal static Color Rule {get{return Tone(0xd4d1c6,0x343434);}}
    internal static Color Track {get{return Tone(0x615248,0x121212);}}
    internal static readonly Color DarkSwitchRed=Color.FromArgb(202,60,54);
    internal static Color CalendarSelectionFill {get{return Tone(0xfae7e0,0x452a29);}}
    internal static Color CalendarSelectionText {get{return Tone(0xa23026,0xffa59b);}}
    internal static Color Glow {get{return Tone(0xffb45c,0x7d7d7d);}}
    internal static Color Core {get{return Tone(0xfff4cf,0xe9e9e9);}}
    internal static Color Good {get{return Tone(0x246444,0xa2deb6);}}
    internal static Color Error {get{return Tone(0xa32735,0xff9d9d);}}
}
}
