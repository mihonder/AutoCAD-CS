namespace CadDustLab;

// Team-aware recoloring for the character silhouettes.
// Teammates render blue, enemies red, both keep their original light/shade
// structure so clothing details stay readable in the vector view.
public static class TeamColors
{
    public const int Ally=0x2F7BD8;
    public const int Enemy=0xD8453A;
    public const int Neutral=0x8F948F;

    public static Patch Tint(Patch patch,int tint)=>patch with{Color=Blend(patch.Color,tint)};

    // Line-art (draft) rendering: silhouettes stay dark while outlines turn bright,
    // so blue and red teams are told apart instantly on AutoCAD's black paper.
    public static Patch SketchTint(Patch patch,int tint)=>patch with{Color=SketchBlend(patch.Color,tint)};

    public static int SketchBlend(int color,int tint)
    {
        int r=(color>>16)&255,g=(color>>8)&255,b=color&255;
        int lum=(r*299+g*587+b*114)/1000;
        double shade=lum<14?.42:.95+.55*(lum/255.0);
        int tr=(tint>>16)&255,tg=(tint>>8)&255,tb=tint&255;
        return Clamp(tr*shade)<<16|Clamp(tg*shade)<<8|Clamp(tb*shade);
    }

    public static int Blend(int color,int tint)
    {
        int r=(color>>16)&255,g=(color>>8)&255,b=color&255;
        int lum=(r*299+g*587+b*114)/1000;
        double shade=.40+.78*(lum/255.0);
        if(lum<20)shade*=.55;
        int tr=(tint>>16)&255,tg=(tint>>8)&255,tb=tint&255;
        return Clamp(tr*shade)<<16|Clamp(tg*shade)<<8|Clamp(tb*shade);
    }

    private static int Clamp(double value)=>value<0?0:value>255?255:(int)value;
}
