namespace LargeScreenClockRevived.ViewModels;

public static class LevelSlotCalculator
{

    public static int SlotFromProgress(double progress) => progress switch
    {
        < 20 => 0,
        < 40 => 1,
        < 60 => 2,
        < 80 => 3,
        _ => 4
    };

    public static readonly uint[] SlotColors =
            { 0xFF4CAF50, 0xFFAED581, 0xFFFFDE02, 0xFFFF9933, 0xFFFF5555 };

    public const uint NormalUnreachedColor = 0xFFB58900;

    public static readonly uint[] SlotTextColorsDark =
            { 0xFF4CAF50, 0xFFAED581, NormalUnreachedColor, 0xFFFF9933, 0xFFFF5555 };

    public static readonly uint[] SlotTextColorsLight =
            { 0xFF2E7D32, 0xFF9E9D24, NormalUnreachedColor, 0xFFC2610A, 0xFFC62828 };

    public static uint[] SlotTextColors(bool light) => light ? SlotTextColorsLight : SlotTextColorsDark;

    public static uint ReachedColorOf(int slot, bool light)
            => slot == 2 ? SlotColors[2] : SlotTextColors(light)[slot];
}
