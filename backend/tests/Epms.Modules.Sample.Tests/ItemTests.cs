using Epms.Kernel.Imports;
using Epms.Modules.Sample.Application;
using Epms.Modules.Sample.Contracts;
using Epms.Modules.Sample.Domain;

namespace Epms.Modules.Sample.Tests;

public sealed class ItemTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Create_normalises_code_and_trims()
    {
        var i = Item.Create(" item-1 ", "  Name ", "  ", null, "u01", Now);
        Assert.Equal("ITEM-1", i.Code);
        Assert.Equal("Name", i.Name);
        Assert.Null(i.Description);
        Assert.Equal(1, i.Version);
        Assert.Equal(7, i.Id.Version);
    }

    [Fact]
    public void Update_bumps_version_only_on_change()
    {
        var i = Item.Create("A", "Name", null, null, null, Now);
        Assert.False(i.Update("Name", null, Now));
        Assert.Equal(1, i.Version);
        Assert.True(i.Update("New", null, Now.AddMinutes(1)));
        Assert.Equal(2, i.Version);
    }

    [Theory]
    [InlineData("", "Name", false)]
    [InlineData("OK-1", "", false)]
    [InlineData("has space", "Name", false)]
    [InlineData("OK-1", "Name", true)]
    public void Validator_rules(string code, string name, bool valid) =>
        Assert.Equal(valid, new CreateItemValidator().Validate(new CreateItemRequest(code, name, null, null)).IsValid);

    [Fact]
    public void Importer_validates_codes_and_uses_code_as_natural_key()
    {
        var imp = new ItemImporter(null!, null!, null!, null!);
        var good = new ImportRow(3, new Dictionary<string, string?> { ["code"] = "it-9", ["name"] = "N" });
        var bad = new ImportRow(4, new Dictionary<string, string?> { ["code"] = "bad code", ["name"] = "N" });
        Assert.Empty(imp.Validate(good));
        Assert.Equal("invalid_code", Assert.Single(imp.Validate(bad)).Code);
        Assert.Equal("IT-9", imp.NaturalKey(good));
        Assert.Equal(SamplePermissions.Import, imp.Permission);
    }
}
