-- Telecommunications: fibre, telephone and cable television in ducts and on
-- poles, their exchanges and headends, and the masts and transmitters on the
-- air (docs/design/NETWORKS.md). Format in Core/Utilities/UtilityContentReader.cs.
--
-- A cable's capacity is the premises it serves: on a 1:32 split each fibre
-- serves 32, a telephone pair one, a coaxial tap one. 'technology' (lines) and
-- 'technologies' (any one will do) say what must be in service for it to be
-- built (TelecomEras). power_watts is drawn all the time; without it the site
-- is down. Money is euros.
-- 'family' is the menu button a type is a variant of (Core/Utilities/UtilityFamilies.cs;
-- "retired": no menu offers it) and 'order' its place there (else the order here).
-- A copy of this is built into Core/Utilities/UtilityCatalog.cs; change both.
return {
  lines = {
    { id = "fibre.cable_96", name = "Fibre cable, {0} fibres", kind = "fibre", layer = "telecom_access", family = "fibre.cable",
      rating = 96, capacity = 3072, cost_per_km = 30000, technology = "fibre" },
    { id = "fibre.cable_288", name = "Fibre cable, {0} fibres", kind = "fibre", layer = "telecom_access", family = "fibre.cable",
      rating = 288, capacity = 9216, cost_per_km = 45000, technology = "fibre" },
    { id = "copper.cable_100", name = "Telephone cable, {0} pairs", kind = "copper", layer = "telecom_access", family = "copper.cable",
      rating = 100, capacity = 100, cost_per_km = 20000, technology = "telephone" },
    { id = "copper.cable_600", name = "Telephone cable, {0} pairs", kind = "copper", layer = "telecom_access", family = "copper.cable",
      rating = 600, capacity = 600, cost_per_km = 35000, technology = "telephone" },
    { id = "copper.overhead_20", name = "Overhead telephone line, {0} pairs", kind = "copper", layer = "telecom_access", family = "copper.cable",
      rating = 20, capacity = 20, overhead = true, cost_per_km = 8000, technology = "telephone" },
    { id = "coax.cable", name = "Cable television cable, {0} taps", kind = "coax", layer = "telecom_access", family = "coax.cable",
      rating = 500, capacity = 500, cost_per_km = 25000, technology = "cable_tv" },
    { id = "coax.trunk", name = "Cable television trunk, {0} taps", kind = "coax", layer = "telecom_access", family = "coax.cable",
      rating = 5000, capacity = 5000, cost_per_km = 40000, technology = "cable_tv" },
  },

  facilities = {
    { id = "fibre.exchange", name = "Fibre exchange, 20 000 premises", kind = "fibre", layer = "telecom_backbone", family = "fibre.exchange",
      role = "outside_connection", capacity = 20000, size = 20, cost = 800000, power_watts = 30000, technologies = { "fibre" } },
    { id = "copper.exchange", name = "Telephone exchange, 10 000 lines", kind = "copper", layer = "telecom_backbone", family = "copper.exchange",
      role = "outside_connection", capacity = 10000, size = 20, cost = 600000, power_watts = 40000, technologies = { "telephone" } },
    { id = "coax.headend", name = "Cable television headend, 20 000 homes", kind = "coax", layer = "telecom_backbone", family = "coax.headend",
      role = "outside_connection", capacity = 20000, size = 20, cost = 700000, power_watts = 25000, technologies = { "cable_tv" } },
    { id = "radio.tv_transmitter", name = "Television transmitter", kind = "radio", layer = "telecom_radio", family = "radio.tv",
      role = "transmitter", size = 20, cost = 1500000, power_watts = 60000, television = true,
      technologies = { "analog_tv", "digital_tv" } },
    { id = "radio.cell_mast", name = "Mobile phone mast", kind = "radio", layer = "telecom_radio", family = "radio.mobile",
      role = "transmitter", size = 8, cost = 150000, power_watts = 5000,
      technologies = { "gsm", "umts", "lte", "nr" } },
    { id = "radio.small_cell", name = "Small cell, 4G and 5G", kind = "radio", layer = "telecom_radio", family = "radio.mobile",
      role = "transmitter", size = 2, cost = 20000, power_watts = 300, small_cell = true,
      technologies = { "lte", "nr" } },
  },
}
