# Economy design

Detailed design for the economy, built up from Tiago's answers. The
roadmap ([ROADMAP.md](../ROADMAP.md)) says when each piece is built.
Decisions are dated; open points are marked **Open**. How it is built is in
[ECONOMY.md](../ECONOMY.md).

## Shape (decided 19 November 2026)

Hybrid. Inside a governed municipality every firm and household is an
agent with its own stock, prices, wages and trips, and goods physically
move on the networks. Neighbouring municipalities and the outside world
run as summed markets per district, trading through real connections. A
neighbour switches to full detail when a human player or an AI mayor
governs it.

## Jobs and wages (decided 19 November 2026)

- Households hold people with an education level and an occupation from a
  small set of skill levels (not hundreds of professions).
- Firms need workers of given skill levels; a job is filled by a person
  whose skill fits and who can reach it in acceptable travel time.
- Wages are set by local supply and demand for each skill level, so labour
  shortages raise wages and unemployment lowers them.

## Municipal taxes (decided 19 November 2026)

- Which taxes exist and who sets them is defined by the ruleset script.
- **Default ruleset: every tax is set locally** by the municipality
  (property, income, business, sales, fees and tariffs). A
  country-realistic ruleset (for example Portugal, where the state sets most
  taxes and the municipality sets property tax, a share of income tax, a
  business surcharge and fees) is an option, loaded by the player or a
  scenario.

## Transfers and grants (decided 19 November 2026)

- Higher government sends regular transfers (in Portugal, the municipal
  financing fund) by formula.
- Project grants (national, EU) are applied for, come with conditions
  (deadlines, co-funding share, what must be built) and can be clawed back
  if the conditions are not met. They tie into politics.

## Debt (decided 19 November 2026)

- Loans from banks with real interest rates that depend on the
  municipality's finances.
- Legal debt limits set by the ruleset; breaching them leads towards
  bankruptcy, which the player accepts or the municipality declares
  through politics (see Decisions in the roadmap).

## Land (decided 19 November 2026)

- The municipality zones land (within the land-use plan); private owners
  and developers decide what gets built and when, based on expected
  return.
- The municipality can buy land, expropriate it through politics with
  compensation, and sell or lease it.

## Housing (decided 19 November 2026)

- Every building has an owner: a landlord, a firm, an owner-occupier
  household, or the municipality.
- Rents and prices follow the market (demand, land value, building
  quality). Households move when they cannot afford their home or find a
  better one.
- Social housing is built or funded by the municipality, with rules on who
  qualifies and what rent they pay.

## Goods (decided 19 November 2026)

- A basic set of broad goods (roughly 20 to 30: food, fuel, building
  materials, machinery, consumer goods, ...) in production chains from raw
  resources to services.
- Goods are content definitions, so mods add goods and chains.

## Firms (decided 19 November 2026)

- Firms are founded, grow, shrink, relocate and go bankrupt on their own,
  driven by demand, costs, workers and access.
- The player attracts firms with incentives: tax breaks, cheap or free
  land, infrastructure, training.
