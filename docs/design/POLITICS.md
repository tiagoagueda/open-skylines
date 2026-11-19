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
