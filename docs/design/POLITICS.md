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

## Built (19 November 2026)

The first version of everything above except agreements with neighbouring
municipalities is in the game: see [POLITICS.md](../POLITICS.md) for how it
works and how other systems plug in.
