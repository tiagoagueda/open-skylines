# Politics design

Detailed design for politics and governance, built up from Tiago's
answers. The roadmap ([ROADMAP.md](../ROADMAP.md)) says when each piece is
built. Decisions are dated; open points are marked **Open**.

## Already decided (see roadmap Decisions)

- The player is local government: mayor, or regional authority over a
  small municipality. Never central government.
- Elections on a real fixed term (4 years in the Portuguese default) and
  local referendums for contested projects; only cheats override them.
- Losing an election is not game over: an AI mayor or another player
  governs, and the player keeps doing politics and can be re-elected.
- The land-use plan changes in game only through politics. The
  municipality grows only by annexation or merger through politics.
- State-owned infrastructure (motorways, heavy rail, national grid) is
  lobbied for, co-funded or objected to, not built by the player.

## God mode exception (decided 19 November 2026)

In god mode the player can also act as the central government: build,
destroy, buy and sell national assets and services (motorways, national
roads, heavy and high-speed rail, the high-voltage grid and national power
plants, ports, airports, state-run health, police and other services),
outside the normal political process.
In normal play the player stays local government only.

## The assembly (decided 19 November 2026)

- An elected municipal assembly with seats per party, from the election
  result by the ruleset's method (D'Hondt in the Portuguese default).
- The player leads a party and needs a majority, alone or in a coalition,
  for decisions that require a vote.
- Parties are generated on a few ideology axes (economy, environment,
  growth, social) and have their own goals; opposition parties propose,
  block and bargain.

## What needs a vote (decided 19 November 2026)

- Set by the ruleset. Default: the budget, taxes, loans above a limit,
  land-use plan changes, expropriations and contested projects need the
  assembly.
- Day-to-day decisions (service levels, transit line changes, small works)
  are the mayor's alone.

## Public opinion (decided 19 November 2026)

- Each household forms opinions from its own experience: commute times,
  rent, services, pollution, noise, safety, jobs. It also reacts to the
  citizen news and opinion feed.
- Opinion is local: people near a project care most (for or against).
- Strong discontent shows as petitions and protests, which move opinion
  and can block or delay decisions.

## Contested projects (decided 19 November 2026)

- A project the ruleset marks as contested (a landfill, a big road, a
  tower in a historic area, ...) goes through a public consultation for a
  realistic period.
- Then an assembly vote or a local referendum decides.
- Opponents can challenge an approved project in court, which delays it
  and can stop it.

## Campaigns (decided 19 November 2026)

- Before an election the player campaigns with promises chosen from a list
  (build a line, freeze a tax, add a park, ...). Voters remember promises;
  broken ones cost trust, kept ones earn it.
- Campaigns are paid from party funds, not the city budget.

## Scandals (decided 19 November 2026)

- No corruption mechanic for the player to exploit.
- Scandals come from real failures: large cost overruns, badly delayed
  projects, a disaster handled poorly, a broken promise. They move opinion
  and can trigger motions against the mayor.

## Other governments (decided 19 November 2026)

- Agreements with neighbouring municipalities: shared services (landfill,
  water supply, transit), cost sharing, boundary changes.
- A national government with its own agenda and its own elections. A
  change in national government shifts transfers, rules and priorities
  for state infrastructure.

## In opposition (decided 19 November 2026)

- Out of office, the player can propose motions, vote in the assembly with
  their party's seats, start petitions, negotiate coalitions and campaign
  for the next election.
- An AI mayor governs according to their party's ideology and promises.
  Built (issue #317): it moves taxes by its party line and builds social
  housing and public services from its agenda, promises first (see
  [POLITICS.md](../POLITICS.md), "The AI mayor builds on its agenda").
  **Open:** roads and transit lines.

## Co-op: shared government (decided 21 November 2026)

A way to play alongside the usual setup where each human or AI governs
its own municipality: several humans share the government of one
municipality, each in a role.

- **Roles** are offices of the municipality, for example mayor, treasurer
  (budget, taxes, debt), public transport manager (lines, fares, fleet),
  planning (zoning, land-use plan proposals), utilities, services. The
  ruleset defines the roles and what each may do, so a country ruleset or a
  mod can add or split roles.
- **Powers follow the role.** A player can only act in their area; the
  treasurer sets the money each department gets, and the others spend
  within it. Decisions that need the assembly still go through it.
- **The mayor leads.** The mayor appoints players to roles (and can
  reshuffle), resolves conflicts between departments, and is the one
  elected. Losing the election ends the whole team's term, as in real
  life; the team carries on as the opposition.
- **Empty roles are run by AI** following the mayor's party line, and a
  player who drops out hands their role to the AI until they return.
- **Mixed games.** Co-op municipalities and single-player municipalities
  (human or AI) can be in the same game, so a team can face a rival human
  mayor next door.

- **Disagreement is politics** (decided 21 November 2026). Team members
  can disagree, in private or in public, and public disagreement moves
  opinion. There is a hierarchy: the mayor can fire anyone below them.
- **A fired or unhappy member stays in the game.** They can run in the
  next election to win their job back or to replace the mayor outright,
  and they can leave for another party (or found one) and campaign
  against their old team.

## Government hierarchy and playable roles (21 November 2026)

Tiago asked for the government hierarchy and which roles are playable with
which tools, as a general governance script the engine can swap for ones
closer to real countries (Portugal, France).

- **Hierarchies are data.** A governance script lists tiers (state,
  region, province, intermunicipal, municipality, sub-municipal), bodies,
  and offices: how each is filled (election, appointment, ex officio), who
  appoints, who it reports to, who may dismiss its holder, whether a
  change needs a vote, whether it is playable (yes, no, god mode only), and
  its permissions. A ruleset names one; the base game ships a generic one
  and the Portuguese and French ones. See [GOVERNANCE.md](../GOVERNANCE.md).
- **Tools follow permissions.** Every command and toolbar tool needs a
  permission (`roads.build`, `finance.taxes`, `transport.lines`...); the
  command queue refuses what the issuer's offices do not allow, and the
  toolbar greys it. Looking is never restricted.
- **Delegation models pelouros and délégations.** Offices like a vereador
  with a pelouro or an adjoint get what the appointer hands them, within a
  list the script allows and what the appointer may do; the appointer can
  take it back at any time. In Portugal and France the head holds the
  executive powers and keeps them while delegating.
- **Single player keeps every tool.** Offices nobody holds are run by their
  appointer, so a lone mayor has the whole town's tools. In co-op the AI
  runs empty offices instead.
- **In opposition, politics only.** Losing the head office ends the term of
  everyone it appointed; the player sits in the opposition office
  (councillor, vereador, conseiller municipal) with voting, petitions,
  motions and campaigning, and no building tools.
- **Playable by default:** the head of the municipality, the team it
  appoints, the opposition seats and sub-municipal heads. Region,
  intermunicipal bodies and the state are run by the game; the state's head
  office (and the French préfet) only in god mode.
- **Built:** the team panel (pictograms; see
  [GOVERNANCE.md](../GOVERNANCE.md), "The team panel"), so the `gov`
  console command is for developers. Territory for sub-municipal offices
  (issue #327): each holder serves one of the map's districts and acts on
  the map only there ([GOVERNANCE.md](../GOVERNANCE.md#territory)).
  The team's politics (issue #328): party colleagues the game plays lose
  loyalty when the head is unpopular, fires colleagues or takes
  responsibilities back, criticise the head in public and at worst quit;
  fired members run against the head, those who quit join the nearest
  rival party; players speak out, change party and run themselves. Public
  statements are news, so they move opinion. Offices the game runs act: so
  far the treasury borrows when overdrawn and repays with money to spare
  ([GOVERNANCE.md](../GOVERNANCE.md#the-teams-politics)).
- **Open:** budget shares per department; parish elections; how a co-op
  lobby assigns elected offices (and so seats a former member who beats the
  head: a candidacy works through opinion only); private disagreement; the
  duties of offices the game runs beyond the treasury (services, transport,
  planning); founding a new party; the French majority bonus in seat
  allocation.

## Built (19 November 2026)

The first version of everything above is in the game: see
[POLITICS.md](../POLITICS.md) for how it works and how other systems plug
in. Agreements with neighbouring municipalities and the region (issue #336,
28 November 2026) came last: waste disposal, shared public transport,
emergency cover, cost sharing and regional co-funding, negotiated in
rounds against each partner's limit and its relations with the city, then
approved by the city's own rules; for now they move money and relations
only (POLITICS.md, "Agreements with the neighbours and the region").
