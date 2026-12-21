using System.Text.Json;
using AF0E.Common.Utils;
using RigCommander.Services;
using Xunit;

namespace RigCommander.Tests;

#pragma warning disable CA1707 // Identifiers should not contain underscores

public sealed class AdifQsoRequestMapperTests
{
    [Fact]
    public void TryMap_PreservesSatelliteFieldsInApiPayload()
    {
        const string raw = "<call:4>W1AW<qso_date:8>20261219<time_on:6>051441<band:4>70cm<mode:3>SSB" +
            "<sat_name:6>HO-113<freq_rx:10>145.861913<band_rx:2>2m<sat_mode:2>UV<prop_mode:3>SAT<EOR>";
        var record = Assert.Single(AdifParser.Parse(raw));
        Assert.True(AdifQsoRequestMapper.TryMap(record.Fields, null, out var payload, out var error), error);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(payload, JsonSerializerOptions.Web));
        var qso = json.RootElement.GetProperty("qso");
        Assert.Equal("HO-113", qso.GetProperty("satName").GetString());
        Assert.Equal(145_861_913, qso.GetProperty("freqRx").GetDouble(), 5);
        Assert.Equal("2m", qso.GetProperty("bandRx").GetString());
        Assert.Equal("UV", qso.GetProperty("satMode").GetString());
        Assert.Equal("SAT", qso.GetProperty("propMode").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("<sat_name:0><freq_rx:0><band_rx:0><sat_mode:0><prop_mode:0>")]
    public void TryMap_AllowsMissingOrEmptySatelliteFields(string satelliteFields)
    {
        var record = Assert.Single(AdifParser.Parse(
            $"<call:4>W1AW<qso_date:8>20261219<time_on:6>051441<band:3>20m<mode:2>CW{satelliteFields}<EOR>"));
        Assert.True(AdifQsoRequestMapper.TryMap(record.Fields, null, out var payload, out var error), error);
        Assert.Null(payload.Qso.SatName);
        Assert.Null(payload.Qso.FreqRx);
        Assert.Null(payload.Qso.BandRx);
        Assert.Null(payload.Qso.SatMode);
        Assert.Null(payload.Qso.PropMode);
    }
}
