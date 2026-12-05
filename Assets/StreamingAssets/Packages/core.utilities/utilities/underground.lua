-- What is laid under roads and in utility galleries (issue #829). Format in
-- Core/Utilities/UtilityContentReader.cs. A copy of this is built into
-- Core/Utilities/UtilityCatalog.cs (module_sizes) and Core/Underground/UtilityGalleries.cs
-- (galleries); change both.
--
-- module_sizes: the sizes each kind of utility can be laid under roads in (the road
-- module menu), the usual one first. Power is a rating in units of 100 V, a pipe its
-- inner diameter in mm, a cable its fibres, pairs or taps. A mod's file adds sizes
-- to a kind (a size is only added once); each size should match a line type.
-- galleries: walk-through boxes under a street, smallest first. Metres and euros;
-- 'space' is the room for lines (a cable tray or a small pipe each); 'order' is the place in the menu.
return {
  module_sizes = {
    power = { 4, 150 },
    water = { 100, 150, 200, 300 },
    gas = { 110, 63, 200 },
    fibre = { 1, 288 },
    copper = { 100, 600 },
    coax = { 500, 5000 },
    heating = { 200, 100 },
    sewage = { 300, 200, 400, 600 },
    storm = { 400, 300, 600, 800 },
  },

  galleries = {
    { id = "gallery.compact", name = "Compact utility gallery", inner_width = 1.8, inner_height = 2.1,
      space = 8, cost_per_metre = 3500, order = 20 },
    { id = "gallery.standard", name = "Utility gallery", inner_width = 2.4, inner_height = 2.5,
      space = 14, large_pipes = true, cost_per_metre = 5500, order = 10 },
    { id = "gallery.twin", name = "Twin-cell utility gallery", inner_width = 4.2, inner_height = 2.6,
      space = 22, large_pipes = true, gas_cell = true, cost_per_metre = 8500, order = 30 },
  },
}
