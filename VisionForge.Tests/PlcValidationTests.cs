using VisionForge.Plc;
using Xunit;

namespace VisionForge.Tests;

public sealed class PlcValidationTests
{
    [Theory]
    [InlineData(PlcBrand.InovanceH5uEasy, "MW20", PlcDataType.Int16)]
    [InlineData(PlcBrand.InovanceH5uEasy, "MW20.15", PlcDataType.Bool)]
    [InlineData(PlcBrand.OmronFins, "D20", PlcDataType.Float64)]
    [InlineData(PlcBrand.OmronFins, "D20.0", PlcDataType.Bool)]
    public void Supported_addresses_are_normalized(PlcBrand brand, string address, PlcDataType type) =>
        Assert.Equal(address, PlcValidation.NormalizeAddress(brand, new(address, "name", type)).Address);

    [Fact]
    public void Bool_and_word_address_mismatch_is_rejected() =>
        Assert.Throws<ArgumentException>(() => PlcValidation.NormalizeAddress(PlcBrand.InovanceH5uEasy, new("MW20", "name", PlcDataType.Bool)));

    [Fact]
    public void Values_use_invariant_and_strict_rules()
    {
        Assert.Equal((uint)10, PlcValidation.ParseValue(PlcDataType.UInt32, "10"));
        Assert.True((bool)PlcValidation.ParseValue(PlcDataType.Bool, "TRUE"));
        Assert.Throws<FormatException>(() => PlcValidation.ParseValue(PlcDataType.Bool, "yes"));
    }
}
