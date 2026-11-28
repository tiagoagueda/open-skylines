# Landmarks to generate

A backlog of 110 real European structures to build as unique landmark
assets, the way `core.landmarks-portugal` builds the Monsanto and Monte da
Virgem towers (see [ASSETS.md](ASSETS.md), "Landmarks, real-world location
and broadcasting"). Each one is:

- **unique** (`[landmark] unique = true`) and carries its real name;
- **at its real place** (`[location]`, taken from OpenStreetMap when it is
  built), so a map made from that place puts it there by itself;
- **true to scale**, stylised like the rest of the base game, drawn by a
  script from published measurements and never from copied drawings;
- in a **pack per country**, `core.landmarks-<country>`, like
  `core.landmarks-portugal`.

Sizes below are rough guides from memory, to be checked against sources
when each one is built. The script's description names its sources, as
`Tools/assets/landmarks_portugal.py` does.

## Generators

Most structures share a shape with others, so a handful of generators with
per-structure measurements covers the list, as `transmitter_tower` covers
both Portuguese towers:

| Generator | What it draws | Count |
| --- | --- | --- |
| `transmitter_tower` (exists) | Concrete TV towers: shaft, head with platforms or a restaurant drum, steel mast | 25 |
| `lattice_tower` | Steel lattice towers and masts, from a frame of legs, rings and bracing | 5 |
| `bridge` | Suspension, cable-stayed, arch, cantilever and stone-arch bridges and aqueducts, in spans. A first suspension bridge exists (`ponte_25_de_abril`: towers, main cables on a parabola, hangers, a Warren stiffening truss, road and rail decks, cable bents, anchorages, the rail tunnel portal, and its curving dual-deck north viaduct as a connected landmark; both declare their motorway and railway as `[deck-*]`, so placing them puts the A2 and the Linha do Sul into the networks, #591, and their towers, piers and deck underside as `[clearance]`, #571), and a bascule (`tower_bridge` in `Tools/assets/landmarks_uk.py`: Gothic towers on piers, high-level walkways, chain-hung side spans and two moving leaves), to be generalised into per-structure measurements | 23 |
| `church` | Naves, transepts, apses, towers, spires and domes from a plan | 16 |
| `historic` | Castles, palaces, gates, arches, amphitheatres and temples | 17 |
| `modern` | Skyscrapers, stadiums and unusual modern buildings, each mostly its own shape | 19 |
| `infrastructure` | Dams, lighthouses, storm barriers, statues | 7 |

The counts add up to 112 because two structures need two generators. The **G** column of each table names the generator.

## Priority

1. **Portugal and Spain first**, for the Lisbon sandbox and Iberian maps
   (marked ★).
2. **Then one or two per country**, so every country has something on a
   real map.
3. **Then the rest**, generator by generator, so each new generator is
   used several times as soon as it exists.

## Rights

Most structures here are old or plain engineering, so a stylised model is
safe. Some recent buildings are still under their architect's copyright in
countries with no or limited freedom of panorama (France, Belgium, Italy
and others). Their models stay stylised, and they are checked before
release: Atomium, Grande Arche, the Louvre Pyramid, the Guggenheim Bilbao,
the Elbphilharmonie, the Oslo Opera House and the night lighting of the
Eiffel Tower (only the lighting is protected, and a model has none). These
are marked †.

## Towers and masts

| # | Structure | Place | Country | Size | G |
|---|---|---|---|---|---|
| 1 | Torre de Telecomunicações de Monsanto (done) ★ | Lisbon | PT | 120 m | transmitter_tower |
| 2 | Torre de Telecomunicações do Monte da Virgem (done) ★ | Vila Nova de Gaia | PT | 177 m | transmitter_tower |
| 3 | Torre de Collserola ★ | Barcelona | ES | 288 m | transmitter_tower |
| 4 | Torrespaña, "El Pirulí" ★ | Madrid | ES | 231 m | transmitter_tower |
| 5 | Berliner Fernsehturm | Berlin | DE | 368 m | transmitter_tower |
| 6 | Olympiaturm | Munich | DE | 291 m | transmitter_tower |
| 7 | Rheinturm | Düsseldorf | DE | 240 m | transmitter_tower |
| 8 | Heinrich-Hertz-Turm | Hamburg | DE | 280 m | transmitter_tower |
| 9 | Fernsehturm Stuttgart | Stuttgart | DE | 217 m | transmitter_tower |
| 10 | Europaturm | Frankfurt | DE | 337 m | transmitter_tower |
| 11 | Žižkov Television Tower | Prague | CZ | 216 m | transmitter_tower |
| 12 | Avala Tower | Belgrade | RS | 205 m | transmitter_tower |
| 13 | Tallinn TV Tower | Tallinn | EE | 314 m | transmitter_tower |
| 14 | Vilnius TV Tower | Vilnius | LT | 326 m | transmitter_tower |
| 15 | Riga Radio and TV Tower | Riga | LV | 368 m | transmitter_tower |
| 16 | Ostankino Tower | Moscow | RU | 540 m | transmitter_tower |
| 17 | Kyiv TV Tower (steel) | Kyiv | UA | 385 m | lattice_tower |
| 18 | Donauturm | Vienna | AT | 252 m | transmitter_tower |
| 19 | Euromast | Rotterdam | NL | 185 m | transmitter_tower |
| 20 | Gerbrandytoren (concrete base, guyed mast) | IJsselstein | NL | 367 m | transmitter_tower |
| 21 | BT Tower | London | UK | 177 m (189 m to the antenna top) | transmitter_tower |
| 22 | Emley Moor transmitter | Kirklees | UK | 330 m | transmitter_tower |
| 23 | Kaknästornet | Stockholm | SE | 155 m | transmitter_tower |
| 24 | Näsinneula | Tampere | FI | 168 m | transmitter_tower |
| 25 | Kamzík TV Tower | Bratislava | SK | about 195 m | transmitter_tower |
| 26 | Sofia TV Tower | Sofia | BG | 206 m | transmitter_tower |
| 27 | Eiffel Tower † | Paris | FR | 330 m | lattice_tower |
| 28 | Blackpool Tower | Blackpool | UK | 158 m | lattice_tower |
| 29 | Shukhov Radio Tower (hyperboloid) | Moscow | RU | about 150 m | lattice_tower |
| 30 | Gliwice Radio Tower (wooden) | Gliwice | PL | 111 m | lattice_tower |

## Bridges and aqueducts

| # | Structure | Place | Country | Size | G |
|---|---|---|---|---|---|
| 31 | Ponte 25 de Abril (suspension) (done) ★ | Lisbon | PT | 2 277 m, towers 190 m | bridge |
| 32 | Ponte Vasco da Gama ★ | Lisbon | PT | 12.3 km, with its viaducts 17 km | bridge |
| 33 | Ponte Luís I (two-deck iron arch) ★ | Porto | PT | 385 m, arch 172 m | bridge |
| 34 | Ponte da Arrábida (concrete arch) ★ | Porto | PT | 614 m, arch 270 m | bridge |
| 101 | Ponte Infante D. Henrique (flat concrete arch) ★ | Porto | PT | 371 m, arch 280 m | bridge |
| 102 | Ponte de São João (railway, concrete box girder) ★ | Porto | PT | 1 028 m, main span 250 m | bridge |
| 103 | Aqueduto das Águas Livres (stone arches over the Alcântara valley) ★ | Lisbon | PT | 941 m over the valley, tallest arch 65 m | bridge |
| 35 | Puente del Alamillo (cable-stayed) ★ | Seville | ES | pylon 142 m | bridge |
| 36 | Aqueduct of Segovia ★ | Segovia | ES | 28 m high | bridge |
| 37 | Tower Bridge (bascule, #40) (done, `core.landmarks-uk`) | London | UK | 244 m, towers 65 m | bridge |
| 38 | Forth Bridge (cantilever) | Queensferry | UK | 2 528 m | bridge |
| 39 | Humber Bridge | Hull | UK | 2 220 m | bridge |
| 40 | Øresund Bridge | Copenhagen–Malmö | DK/SE | 7.8 km, pylons 204 m | bridge |
| 41 | Great Belt East Bridge | Storebælt | DK | 6.8 km, pylons 254 m | bridge |
| 42 | Millau Viaduct | Millau | FR | 2 460 m, mast tops 343 m | bridge |
| 43 | Pont du Gard | Vers-Pont-du-Gard | FR | 49 m high | bridge |
| 44 | Erasmusbrug | Rotterdam | NL | 802 m, pylon 139 m | bridge |
| 45 | Charles Bridge | Prague | CZ | 516 m | bridge |
| 46 | Ponte Vecchio | Florence | IT | 95 m | bridge |
| 47 | Széchenyi Chain Bridge | Budapest | HU | 375 m | bridge |
| 48 | Most SNP, with its "UFO" restaurant | Bratislava | SK | 431 m, pylon 85 m | bridge |
| 49 | Rion–Antirion Bridge | Patras | GR | 2 880 m | bridge |
| 50 | Kapellbrücke and Wasserturm | Lucerne | CH | 204 m | bridge |

## Churches and cathedrals

| # | Structure | Place | Country | Size | G |
|---|---|---|---|---|---|
| 51 | Mosteiro dos Jerónimos ★ | Lisbon | PT | 300 m front | church |
| 52 | Torre dos Clérigos ★ | Porto | PT | 76 m | church |
| 53 | Sagrada Família ★ | Barcelona | ES | 172.5 m | church |
| 54 | Seville Cathedral and the Giralda ★ | Seville | ES | Giralda 104 m | church |
| 55 | Cologne Cathedral | Cologne | DE | 157 m | church |
| 56 | Notre-Dame de Paris | Paris | FR | 96 m spire | church |
| 57 | Strasbourg Cathedral | Strasbourg | FR | 142 m | church |
| 58 | Mont-Saint-Michel abbey and village | Normandy | FR | 92 m above the sands | church, historic |
| 59 | St Peter's Basilica | Vatican City | VA | 136.6 m dome | church |
| 60 | Milan Cathedral | Milan | IT | 108.5 m | church |
| 61 | Florence Cathedral | Florence | IT | 114.5 m dome | church |
| 62 | St. Stephen's Cathedral | Vienna | AT | 136 m | church |
| 63 | St Paul's Cathedral | London | UK | 111 m | church |
| 64 | Hagia Sophia | Istanbul | TR | 55 m dome | church |
| 65 | Hallgrímskirkja | Reykjavík | IS | 74.5 m | church |

## Castles, palaces and monuments

| # | Structure | Place | Country | Size | G |
|---|---|---|---|---|---|
| 66 | Torre de Belém ★ | Lisbon | PT | 30 m | historic |
| 67 | Castelo de São Jorge ★ | Lisbon | PT | | historic |
| 68 | Palácio da Pena ★ | Sintra | PT | | historic |
| 104 | Arco da Rua Augusta and the Praça do Comércio ★ | Lisbon | PT | arch 30 m; square about 175 × 175 m with its arcades | historic |
| 105 | Praça de Touros do Campo Pequeno (neo-Mudéjar bullring) ★ | Lisbon | PT | | historic |
| 69 | Alhambra ★ | Granada | ES | | historic |
| 70 | Colosseum | Rome | IT | 48 m | historic |
| 71 | Leaning Tower of Pisa | Pisa | IT | 56 m, 4° lean | historic |
| 72 | Parthenon and the Acropolis | Athens | GR | | historic |
| 73 | Palace of Westminster and the Elizabeth Tower (Big Ben) | London | UK | 96 m tower | historic |
| 74 | Stonehenge | Wiltshire | UK | 4 m stones | historic |
| 75 | Brandenburg Gate | Berlin | DE | 26 m | historic |
| 76 | Neuschwanstein Castle | Schwangau | DE | | historic |
| 77 | Arc de Triomphe | Paris | FR | 50 m | historic |
| 78 | Prague Castle and St Vitus Cathedral | Prague | CZ | 99 m tower | historic, church |
| 79 | Hungarian Parliament Building | Budapest | HU | 96 m | historic |

## Modern buildings and stadiums

| # | Structure | Place | Country | Size | G |
|---|---|---|---|---|---|
| 80 | Torre Vasco da Gama ★ | Lisbon | PT | 145 m | modern |
| 81 | Estádio da Luz ★ | Lisbon | PT | 65 000 seats | modern |
| 106 | Gare do Oriente (station and its platform canopy) ★ | Lisbon | PT | | modern |
| 107 | Oceanário de Lisboa ★ | Lisbon | PT | | modern |
| 108 | Pavilhão de Portugal (the hanging concrete canopy) ★ | Lisbon | PT | canopy about 65 × 58 m | modern |
| 109 | MEO Arena ★ | Lisbon | PT | | modern |
| 110 | Arquivo Nacional da Torre do Tombo ★ | Lisbon | PT | | modern |
| 82 | Torre Glòries ★ | Barcelona | ES | 144 m | modern |
| 83 | Guggenheim Museum Bilbao ★ † | Bilbao | ES | | modern |
| 84 | The Shard | London | UK | 310 m | modern |
| 85 | 30 St Mary Axe, "the Gherkin" | London | UK | 180 m | modern |
| 86 | Commerzbank Tower | Frankfurt | DE | 259 m | modern |
| 87 | Elbphilharmonie † | Hamburg | DE | 110 m | modern |
| 88 | Turning Torso | Malmö | SE | 190 m | modern |
| 89 | Palace of Culture and Science | Warsaw | PL | 237 m | modern |
| 90 | Lakhta Center | Saint Petersburg | RU | 462 m | modern |
| 91 | Atomium † | Brussels | BE | 102 m | modern |
| 92 | Grande Arche de la Défense † | Paris | FR | 110 m | modern |
| 93 | Oslo Opera House † | Oslo | NO | | modern |

## Infrastructure and statues

| # | Structure | Place | Country | Size | G |
|---|---|---|---|---|---|
| 94 | Cristo Rei ★ | Almada | PT | 110 m with its pedestal | infrastructure |
| 95 | Barragem do Alqueva ★ | Moura | PT | 96 m high, 458 m crest | infrastructure |
| 96 | Torre de Hércules (Roman lighthouse) ★ | A Coruña | ES | 55 m | infrastructure |
| 97 | Grande Dixence Dam | Valais | CH | 285 m | infrastructure |
| 98 | Phare de Cordouan | Gironde estuary | FR | 68 m | infrastructure |
| 99 | Thames Barrier | London | UK | 520 m | infrastructure |
| 100 | Maeslantkering | Hook of Holland | NL | two 210 m gates | infrastructure |

