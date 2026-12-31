using LargeScreenClockRevived.ViewModels;
using Xunit;

namespace LargeScreenClockRevived.Tests.ViewModels;

public sealed class LevelSlotCalculatorTests
{
    [Theory]
    [InlineData(-1.0, 0)]
    [InlineData(0.0, 0)]
    [InlineData(19.999, 0)]
    [InlineData(20.0, 1)]
    [InlineData(39.999, 1)]
    [InlineData(40.0, 2)]
    [InlineData(59.999, 2)]
    [InlineData(60.0, 3)]
    [InlineData(79.999, 3)]
    [InlineData(80.0, 4)]
    [InlineData(100.0, 4)]
    public void SlotFromProgressUsesExpectedBandBoundaries(double progress, int expectedSlot)
    {
        Assert.Equal(expectedSlot, LevelSlotCalculator.SlotFromProgress(progress));
    }

    [Fact]
    public void PaletteMatchesDisplayContract()
    {
        Assert.Equal(
            new uint[] { 0xFF4CAF50, 0xFFAED581, 0xFFFFDE02, 0xFFFF9933, 0xFFFF5555 },
            LevelSlotCalculator.SlotColors);
        Assert.Equal(0xFFB58900u, LevelSlotCalculator.NormalUnreachedColor);
        Assert.Equal(
            new uint[] { 0xFF4CAF50, 0xFFAED581, 0xFFB58900, 0xFFFF9933, 0xFFFF5555 },
            LevelSlotCalculator.SlotTextColorsDark);
        Assert.Equal(
            new uint[] { 0xFF2E7D32, 0xFF9E9D24, 0xFFB58900, 0xFFC2610A, 0xFFC62828 },
            LevelSlotCalculator.SlotTextColorsLight);
        Assert.Same(LevelSlotCalculator.SlotTextColorsLight, LevelSlotCalculator.SlotTextColors(light: true));
        Assert.Same(LevelSlotCalculator.SlotTextColorsDark, LevelSlotCalculator.SlotTextColors(light: false));
    }

    [Fact]
    public void ReachedColorUsesSlotColorForNormalAndThemeTextColorOtherwise()
    {
        for (var slot = 0; slot < 5; slot++)
        {
            if (slot == 2)
            {
                Assert.Equal(LevelSlotCalculator.SlotColors[slot], LevelSlotCalculator.ReachedColorOf(slot, false));
                Assert.Equal(LevelSlotCalculator.SlotColors[slot], LevelSlotCalculator.ReachedColorOf(slot, true));
                continue;
            }

            Assert.Equal(
                LevelSlotCalculator.SlotTextColorsDark[slot],
                LevelSlotCalculator.ReachedColorOf(slot, light: false));
            Assert.Equal(
                LevelSlotCalculator.SlotTextColorsLight[slot],
                LevelSlotCalculator.ReachedColorOf(slot, light: true));
        }
    }
}
