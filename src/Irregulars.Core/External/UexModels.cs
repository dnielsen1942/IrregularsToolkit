using System.Text.Json.Serialization;

namespace Irregulars.Core.External;

public sealed class UexEnvelope<T>
{
    [JsonPropertyName("status")] public string? Status { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
    [JsonPropertyName("data")] public List<T>? Data { get; set; }
}

public sealed class UexPrice
{
    [JsonPropertyName("id_commodity")] public int CommodityId { get; set; }
    [JsonPropertyName("id_terminal")] public int TerminalId { get; set; }
    [JsonPropertyName("commodity_name")] public string? CommodityName { get; set; }
    [JsonPropertyName("terminal_name")] public string? TerminalName { get; set; }
    [JsonPropertyName("price_buy")] public double? PriceBuy { get; set; }
    [JsonPropertyName("price_buy_avg")] public double? PriceBuyAvg { get; set; }
    [JsonPropertyName("price_sell")] public double? PriceSell { get; set; }
    [JsonPropertyName("price_sell_avg")] public double? PriceSellAvg { get; set; }

    /// <summary>SCU available to buy at the terminal.</summary>
    [JsonPropertyName("scu_buy")] public double? ScuBuy { get; set; }
    [JsonPropertyName("scu_buy_avg")] public double? ScuBuyAvg { get; set; }

    /// <summary>SCU the terminal will take when selling to it.</summary>
    [JsonPropertyName("scu_sell")] public double? ScuSell { get; set; }
    [JsonPropertyName("scu_sell_avg")] public double? ScuSellAvg { get; set; }
    [JsonPropertyName("scu_sell_stock")] public double? ScuSellStock { get; set; }

    [JsonPropertyName("container_sizes")] public string? ContainerSizes { get; set; }
    [JsonPropertyName("date_modified")] public long? DateModified { get; set; }
}

public sealed class UexTerminal
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("fullname")] public string? FullName { get; set; }
    [JsonPropertyName("nickname")] public string? Nickname { get; set; }
    [JsonPropertyName("displayname")] public string? DisplayName { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("type")] public string? Type { get; set; }
    [JsonPropertyName("star_system_name")] public string? StarSystem { get; set; }
    [JsonPropertyName("planet_name")] public string? Planet { get; set; }
    [JsonPropertyName("orbit_name")] public string? Orbit { get; set; }
    [JsonPropertyName("moon_name")] public string? Moon { get; set; }
    [JsonPropertyName("space_station_name")] public string? SpaceStation { get; set; }
    [JsonPropertyName("outpost_name")] public string? Outpost { get; set; }
    [JsonPropertyName("city_name")] public string? City { get; set; }
    [JsonPropertyName("max_container_size")] public int? MaxContainerSize { get; set; }
    [JsonPropertyName("has_loading_dock")] public int? HasLoadingDock { get; set; }
    [JsonPropertyName("has_freight_elevator")] public int? HasFreightElevator { get; set; }
    [JsonPropertyName("is_refinery")] public int? IsRefinery { get; set; }
    [JsonPropertyName("is_available_live")] public int? IsAvailableLive { get; set; }

    [JsonIgnore]
    public string Label => DisplayName ?? Nickname ?? Name ?? $"Terminal {Id}";

    /// <summary>The body the terminal sits on/around: moon, else planet, else orbit.</summary>
    [JsonIgnore]
    public string? Body => Moon ?? Planet ?? Orbit;

    /// <summary>The planet-level group (moons roll up to their planet).</summary>
    [JsonIgnore]
    public string? PlanetGroup => Planet ?? Orbit;
}

public sealed class UexVehicle
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("name_full")] public string? NameFull { get; set; }
    [JsonPropertyName("slug")] public string? Slug { get; set; }
    [JsonPropertyName("company_name")] public string? Company { get; set; }
    [JsonPropertyName("scu")] public double? Scu { get; set; }
    [JsonPropertyName("crew")] public string? Crew { get; set; }
    [JsonPropertyName("mass")] public double? Mass { get; set; }
    [JsonPropertyName("length")] public double? Length { get; set; }
    [JsonPropertyName("width")] public double? Width { get; set; }
    [JsonPropertyName("height")] public double? Height { get; set; }
    [JsonPropertyName("fuel_quantum")] public double? FuelQuantum { get; set; }
    [JsonPropertyName("fuel_hydrogen")] public double? FuelHydrogen { get; set; }
    [JsonPropertyName("container_sizes")] public string? ContainerSizes { get; set; }
    [JsonPropertyName("pad_type")] public string? PadType { get; set; }
    [JsonPropertyName("is_cargo")] public int? IsCargo { get; set; }
    [JsonPropertyName("is_mining")] public int? IsMining { get; set; }
    [JsonPropertyName("is_salvage")] public int? IsSalvage { get; set; }
    [JsonPropertyName("is_military")] public int? IsMilitary { get; set; }
    [JsonPropertyName("is_ground_vehicle")] public int? IsGroundVehicle { get; set; }
    [JsonPropertyName("is_spaceship")] public int? IsSpaceship { get; set; }
    [JsonPropertyName("is_tractor_beam")] public int? IsTractorBeam { get; set; }
    [JsonPropertyName("is_refinery")] public int? IsRefinery { get; set; }
    [JsonPropertyName("is_medical")] public int? IsMedical { get; set; }
    [JsonPropertyName("is_concept")] public int? IsConcept { get; set; }

    [JsonIgnore] public string Label => NameFull ?? Name ?? $"Vehicle {Id}";

    /// <summary>Editable combo boxes show ToString(), not DisplayMemberPath, so return the readable name.</summary>
    public override string ToString() => Label;

    /// <summary>Largest container the ship takes, from container_sizes ("1,2,4,8").</summary>
    [JsonIgnore]
    public int MaxContainer =>
        (ContainerSizes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(s => int.TryParse(s.Trim(), out var n) ? n : 0).DefaultIfEmpty(32).Max();
}

public sealed class UexCommodity
{
    [JsonPropertyName("id")] public int Id { get; set; }
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("kind")] public string? Kind { get; set; }
    [JsonPropertyName("price_buy")] public double? PriceBuy { get; set; }
    [JsonPropertyName("price_sell")] public double? PriceSell { get; set; }
    [JsonPropertyName("is_raw")] public int? IsRaw { get; set; }
    [JsonPropertyName("is_refined")] public int? IsRefined { get; set; }
    [JsonPropertyName("is_mineral")] public int? IsMineral { get; set; }
    [JsonPropertyName("is_illegal")] public int? IsIllegal { get; set; }
    [JsonPropertyName("is_volatile_qt")] public int? IsVolatileQt { get; set; }
    [JsonPropertyName("is_harvestable")] public int? IsHarvestable { get; set; }
}
