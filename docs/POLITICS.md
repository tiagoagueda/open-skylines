# Politics

How local politics works in the game and how other systems plug into it.
The design and Tiago's decisions are in [design/POLITICS.md](design/POLITICS.md);
the rules each country sets (elections, seats, what needs a vote) are in
[RULESETS.md](RULESETS.md).

## Where it lives

| Where | What |
| --- | --- |
| `Core/Politics` | The model, plain C# (no Unity): `PoliticsWorld` and its parts. Linked into the pure .NET build |
| `Core/Politics/Seams.cs` | What politics needs from other systems (`IPoliticalRules`, `IVoterDirectory`, `ICityReadings`) |
| `Core/Politics/Stubs.cs` | Stand-ins until those systems plug in (the stand-in electorate only in tests and tools), and `SimpleRules` for tests |
| `Core/Politics/HouseholdVoters.cs`, `Simulation/People/PeopleVoters.cs` | The electorate from the people model's households (issue #314) |
| `Scripting/RulesetPolitics.cs` | `IPoliticalRules` over the ruleset in force |
| `Scripting/PoliticsSystem.cs` | Starts politics on the first tick, steps it each calendar day, posts its news, carries out what it enacts |
| `Commands/PoliticsCommands.cs` | Player actions, and `PoliticalGate` for decisions that need a vote (taxes, fees, loans, transit lines) |
| `UI/Politics/PoliticsHud.cs` | The politics panel (toolbar button, key P) |
| `Tests/EditMode/PoliticsModelTests.cs` | Model tests; run in Unity and with `dotnet test DotNet/OpenSquare.Pure.sln` |
| `Core/Politics/Agreements.cs`, `Commands/AgreementCommands.cs`, `Simulation/Economy/AgreementSystem.cs` | Agreements with the neighbours and the region (issue #336): kinds, negotiation, monthly money, saving |
| `Core/Politics/Governance` | The government hierarchy: offices, who appoints whom, what each office may do. See [GOVERNANCE.md](GOVERNANCE.md) |

Everything is deterministic: integer arithmetic, and every random draw is
a hash of the game seed and what it is about (`PoliticsRandom`), so the same
seed and the same commands give the same politics on every machine.

## The pieces

**Parties.** `PartyGenerator` invents 5 parties (2 to 8 with
`PoliticsSetup.PartyCount`) spread over four axes from -100 to 100:
economy (public services or low taxes), environment, growth and society.
Names and colours follow where each stands; names are proper nouns and are
not translated. Party 0 is the player's. Each party has trust (0 to 100 %),
funds (a subsidy per vote and members' dues, never the city budget) and
goals from the promise list it agrees with most.

**The assembly.** When the game starts, the player's party governs as the
largest party, often without a majority. Each elected body of the ruleset
gets its seats from `SeatsFor` and `AllocateSeats` (D'Hondt and the
others, with France's majority bonus, `MajorityBonus`, where the body has
`majority_bonus`). The mayor comes from the most voted list in `mayor_from`.

**Opinion.** Each household (from `IVoterDirectory`) gets a position on the
axes from its traits (income, home ownership, age, education, religion)
and satisfaction on eight topics from its own life: commute, housing
costs, services, pollution, noise, safety, jobs and taxes. Satisfaction
moves an eighth of the way to what life is like each week, so opinion
has memory. Approval of the mayor adds trust in the mayor's party, how
close the household stands to it, the news it heard (local stories count
double nearby) and projects near its home. `approval` is the share of
electors above the line; it is also the ruleset statistic `approval`.

**The opinion map mode.** The Opinion overlay (`UI/Hud/OpinionOverlay.cs`)
tints the ground by what the households around each place think:
`OpinionMap` (Core/Politics) spreads each household's view from its home
over about 200 m (more on large towns), weighted by its electors and
fading smoothly with distance, and shows the weighted average; places no
household reaches stay untinted. Red is against, pale is undecided, blue
approves. It shows approval of the mayor; the legend's last row switches
it to satisfaction with one topic at a time. It is rebuilt once a game day
while shown (at most every two seconds) and only reads `Electorate`.

**Opinion over time** (issue #755). On the first day with electors and then
on the first of each month, politics keeps the town's satisfaction with each
topic and the mayor's approval (`PoliticsWorld.TopicPolls`, the latest 240
months, saved); a town with no electors is not polled. The politics panel's
Public opinion tab draws four lines from them (`PollThemes`): housing
(housing costs), traffic (commutes), safety, and the environment (air and
noise, averaged), over the last five years, with the chronicle's events
marked as on the statistics window's charts ([UI.md](UI.md), "Charts").
Not yet: the other topics (services, jobs, taxes) and approval on the chart,
polls by district, and polls of a town before this was saved (an older
save's chart starts on the next day played).

**News and the citizen feed.** Everything that happens is a `NewsItem`
with a sentiment towards a party; households read it and it fades over
weeks. Once a month residents complain about their worst topic (or praise
their best). News goes to the notification timeline (areas Politics and
Citizens).

**Proposals.** Anything that needs deciding goes through
`PoliticsWorld.Submit` (or `PoliticsSession.Gate`). The ruleset's tier for
the decision kind and cost says who decides:

1. Public consultation for `consultation_days`, if any.
2. The national government's opinion, if `state_opinion`.
3. A vote of the body (after a week on the agenda), a local referendum
   (45 days), the mayor, or the state.
4. If approved and contested (or a plan change, expropriation, heritage
   demolition or annexation): 30 days in which opponents may go to court;
   a case takes 6 to 18 months and may annul the approval.
5. Enacted: `PoliticsWorld.Enacted` fires and the requester carries it out.

The mayor's own day-to-day decisions (`by = "mayor"`, no consultation) are
enacted at once. Parties vote by their line, what their voters think, and
loyalty: coalition partners back the mayor, the opposition leans against.
The player chooses their party's vote on each proposal.

**Votes explained** (issue #763). A vote of an elected body records, for
each party, its seats that day and why it voted as it did
(`VoteRecord.Ballots`, saved): either something settled it (the player's
choice, the player's own proposal, or its place in a motion of no
confidence) or it weighed the proposal. A weighed vote keeps the points
that were added up: half its agreement with where the proposal pushes the
town, the residents for it less those against (-100 to 100), -40 when half
the neighbours or more are against, and +300 for its own proposal, +120 for
a partner of the mayor, -40 for the opposition, or -60 for the mayor's party
on another's proposal. Above 30 votes for, below -30 against. In the
proposals tab, the "i" button on a voted proposal lists the parties with
seats, how each voted and the two heaviest reasons for it
(`VoteExplanation.Why`; the points are in the tooltip). A vote saved before
this shows how each party voted without reasons. A referendum records what
moved its voters (`VoteRecord.Reasons`, saved): each part of the stances of
those who voted, weighed by their electors (their views against the
proposal's, what it does for the whole town, what it does to the streets
near it), the topic that weighed most for the side that won, and how those
living near it voted. Its card says the two parts that weighed most for the
winning side ("What weighed most: what it would do to the whole town, above
all to pollution; those living near it were against it",
`ReferendumExplanation`) and the share near it that voted for it. A
referendum saved before this shows its result only. Not yet: votes of
proposals older than the tab lists (120 days).

**Contested projects** (issue #315). The ruleset's `contested_projects`
([RULESETS.md](RULESETS.md#contested-projects)) lists the buildings that
need consent: by default a landfill, coal, nuclear and waste-to-energy
power stations and large sewage works. Placing one
(`PlaceServiceBuildingCommand`, `PlaceUtilityFacilityCommand`) first
checks the site and the money, then submits a `contested_project`
proposal through `ContestedProjects.Consent` (one helper over
`PoliticsSession.Gate` that any system can use): sides for and against
come from the kind of project (`ContestedProjects.Profile`: waste and
fossil power hurt the neighbours' air, nuclear their sense of safety,
all help the town's services), the neighbours are those within a
kilometre. The tool says "Proposed"; nothing is built or paid until
the proposal is enacted, when the approved copy of the command (kept in
saved games as payload `services.building` or `utilities.facility`)
builds it, if the site and the budget still allow. The scenario editor,
the state's own work and god mode skip it. Dams (#399) and quarries
(#136, environmental permits) have their own rules on the same gate.

**Expropriation and heritage demolition** (issue #324). Expropriating a
private building (`ExpropriateBuildingCommand`, `Expropriation.Request`)
is an `expropriation` proposal costing its compensation, contested when
people live there; pulling down a protected building
(`DemolishBuildingCommand` on a listed building or one in a heritage
area, `HeritageDemolition.Request`) is a `heritage_demolition` proposal,
always contested. Both carry the approved command as their payload and
can be challenged in court; see "Expropriation and heritage demolition"
in [design/LAND.md](design/LAND.md).

**Heritage listing** (issue #277). Listing a building as heritage
(`SetHeritageListingCommand`, `HeritageListing.ListRequest`) is a change
to the urban plan, a `land_use_plan_change` proposal; lifting a listing
(`HeritageListing.DelistRequest`) is decided like a heritage demolition,
a `heritage_demolition` proposal, always contested. See "Heritage
protection" in [design/LAND.md](design/LAND.md).

**Public works** (issue #323). Every other public service building or
utility facility the city pays for is a `works` decision, decided by the
ruleset's tier for what the city pays (`Core/Politics/PublicWorks.cs`,
tested in .NET by `PublicWorksTests`): default rules, the mayor alone up to
5 M€ and then the assembly; Portugal, the presidente up to 149 639,37 €
(Decreto-Lei 197/99, art. 18.º) and then the câmara; France, the maire up
to 216 000 € (the EU threshold for 2026-2027) and then the conseil municipal. `PublicWorks.MayorsOwn` checks
the tier first, so work within the mayor's own leaves no proposal behind;
above it `PublicWorks.Consent` submits the proposal (the town's services
gain, the taxes feel the bill, neighbours within a few hundred metres
the building works) and the same approved copy and payloads as contested
projects build it once enacted. A contested project is only ever asked as
one. Roads and the transit and network lines are not put to a vote yet.

**Local opposition.** A proposal with a place and a radius has effects
per topic on neighbours and on the whole town. Households near a landfill
oppose it much more than the rest. When a third of the neighbours (or 40 %
of the town) are against, residents start a petition; signatures grow
daily. A delivered petition (2 % of electors) extends the consultation by
15 days; 8 % forces a referendum where the ruleset allows one. Furious
neighbours protest, which delays the decision a week each time (three at
most). Opposition near the mayor's projects lowers approval there.

**Promises as goals** (issue #657). The player's party's open promises
show as goals with progress bars on the next-goal card, and all its
promises in the politics panel's campaign tab ([UI.md](UI.md), "Next-goal
card"). `PoliticsWorld.ProgressOf` measures them as they are judged: a
build, a tax cut, more jobs or stopping a project is done or not; an
"improve" promise fills as satisfaction rises towards the 3 points it needs;
a tax freeze or no new debt fills with the time it has held and empties the
moment it no longer does. Not yet: other parties' promises as bars.

**Campaigns and promises.** The campaign opens 90 days before the
election. The player picks up to three promises from the list (freeze or
cut a tax, build a park, a transit line, social housing, a school or a
road, shorter commutes, cleaner air, safer streets, affordable homes,
quieter streets, more jobs, no new debt) and spends party funds for reach
(a euro per elector reaches everyone). Promises appeal to voters who
worry about their topic. AI parties promise their goals. Promises are
judged against what really happens: a frozen tax that goes up is broken
that day; a build promise is kept when the building system reports the
build (`ReportBuilt("park")`); the rest are judged on the election's eve.
The real city reports its builds (issue #316, tags in `PromiseTags`): a
park, playground or town square placed (service category `parks`) is a
`park`; a primary or secondary school (`education.*`, not day care or
higher education) a `school`; a new bus, tram or train line, a funicular
or a cable car a `transit` line; a building bought for social housing
`social_housing`; and a municipal road with traffic lanes a `road` (bare
track and the state's roads do not count). The scenario editor's builds
never count.
Kept promises add trust, broken ones cost trust and are scandals. Promises
of parties that do not govern lapse. Coalition agreements are promises
too: a partner's price for joining is its top goal, and breaking it makes
the partner leave.

**Scandals.** There is no corruption to exploit. Scandals come only from
real failures other systems report with `ReportFailure`: a cost overrun of
25 % or more, a delay of 50 % or more, a disaster handled poorly, an
outage that drags on, or a broken promise. A big one lets the opposition
table a motion of no confidence when it holds the seats; if it passes,
the largest party that voted for it takes the office.

Outages come from the real city (issue #316): after every solve the
utility system tells politics how many buildings are dark (tripped lines,
rolling blackouts) and how many have too little water or none
(`ReportOutage`). When at least a tenth of the city's buildings
(`OutageScandalBp`) have been without for two days (`OutageGraceDays`),
it is a scandal for the mayor's party ("Scandal: the blackout drags on
for days"), costing trust by how much of the city it left without; half
the city or more is a big one. One scandal per outage, and at most one
per utility every 30 days (`OutageCooldownDays`); an outage that falls
below a tenth is over. The outages being watched are saved (politics
section version 3). Construction has no overruns or delays yet (works
cost what they are priced and take the days they are planned), so
nothing reports `CostOverrun` or `Delay` from the city; nor are disasters
judged (`DisasterResponse`) until there is a response to judge.

**Bankruptcy** (issue #306). When the municipality has been insolvent for
three months and the player has not accepted bankruptcy, the largest party
outside the government with seats moves to declare it (an AI mayor's
office does when the player is in opposition), at most once a year
(`PoliticsWorld.BankruptcyMover`, `PlayerRequests.Bankruptcy`, kind
`bankruptcy`). It is decided under the ruleset's `bankruptcy` approvals;
where the ruleset has none, the mayor's body votes on a motion from outside
the mayor's side. Enacted, the state takes over the finances (see
[ECONOMY.md](ECONOMY.md), "Insolvency and bankruptcy").

**Annexation and merger** (issue #337). The municipality grows only
through politics, never by buying land. Two decisions, both needing
`politics.territory` (the mayors' `politics.*` covers it):

- **Annexation** (`AnnexTerritoryCommand`, console `territory annex
  <number> <x> <z> [radius]`): the land of one neighbour within a radius
  (at most 2 km) of a point, where it borders the municipality, becomes
  the municipality's. Decision kind `annexation`
  (`PlayerRequests.Annexation`): contested, so courts can hear a challenge;
  it has a place and a radius, so households near it have their say. The
  title gives the hectares and about how many of the neighbour's residents
  live there (its residents spread evenly over its land).
- **Merger** (`MergeNeighbourCommand`, console `territory merge <number>`):
  all of a bordering neighbour's land becomes the municipality's. Decision
  kind `merger` (`PlayerRequests.Merger`); its effect names the neighbour,
  so `PoliticsSystem` carries it out from the effect when a save could not
  bring the command back.

Who decides is the ruleset's: generic, two thirds of the assembly for an
annexation (a referendum allowed) and a referendum for a merger; Portugal,
the state for both (Parliament sets municipal boundaries); France, the
state for an annexation and two thirds of the conseil municipal for a
commune nouvelle. The proposal carries the approved copy of the command
(payloads `territory.annex` and `territory.merge`, kept by saved games),
which checks the land again when enacted and refuses, with a
notification, when it no longer can be done. Enacted, the territory
layer's cells are redrawn as the governed municipality's (layer
overrides, saved in `core.map`), so zoning, the land-use plan and
districts reach them, their lanes carry agents and traffic and trade
resync. The neighbour's record shrinks with its land (`NeighbourSet.Cede`:
residents, jobs and their history in proportion to the cells it lost); a
merged neighbour, or one annexed down to nothing, leaves the neighbours
altogether (`NeighbourSet.Merge`): no more summed figures, trade region,
utility contracts or background traffic. The pure part
(`Core/Territory/BoundaryChanges.cs`: the cells, whether they border the
municipality) is tested in .NET by `BoundaryChangeTests`.

**Its residents move in** (issue #576). Before the land changes hands, the
residents the neighbour's record counted on it (its share of them for an
annexation, all of them for a merger) move into the vacant homes of the
buildings standing there, drawn from the place's census or the country's
(`Simulation/People/TerritorySettlement.cs`, as a real city's starting
population is; the same draws on every machine). A governed neighbour's
people already live there as households, so none are added. Homes the land
does not have leave the rest uncounted: the city's population is what its
homes hold.

**From the map** (issue #576): the Planning group's "Annex land" tool
(`Presentation/Tools/AnnexTool.cs`, permission `politics.territory`) is a
round brush over a neighbour's land (`[` and `]` resize it): its hint gives
the terms, the hectares under it and the residents and jobs of the
neighbour's record that go with them, and a click sends the annexation.

**The neighbour's own say** (issue #576, `Core/Politics/BoundaryVotes.cs`).
Before the city's politics sees an annexation or a merger, a summed
neighbour's assembly votes on it (`BoundaryVotes.AgreesToCede`): its
relations with the city (0 to 100, 50 neutral, from the agreements'
book), less the share of its land and the residents it would lose (a
merger weighs as a quarter of its land and people: a union, not a loss),
leaning with a draw of its own (the world seed, the neighbour, the day), so
every machine decides the same. A governed neighbour's players decide in
politics instead.

**Neighbours propose too** (issue #576, `Commands/BoundaryCommands.cs`).
Once a month (`GovernanceSystem`) `BoundaryVotes.Plan` may have one summed
neighbour, each about once in five years, come with an offer: a small
(5 000 residents or fewer) or shrinking town offers land of its own
bordering the city (an annexation proposal of 200 m around a border cell,
its assembly having agreed), a large growing one (1.5 % a year or more)
asks for land of the city's bordering it (`BoundaryVotes.Cession`, decision
kind `annexation`, the city giving up the land). The city's politics
decides either under the ruleset's `annexation` approvals. Ceding
(`CedeTerritoryCommand`, the rules' only, payload `territory.cede`) redraws
the city's cells within the circle that border the neighbour as its, and
the households living there leave the full simulation for its record with
the jobs of its buildings (`NeighbourSet.Gain`).

Not built yet: drawing an area of any shape (the brush is round).

**Elections.** On the ruleset's election day each household turns out
(more often when it feels strongly, is older or better educated) and votes
for the party it likes best: closeness, trust, the mayor's record for the
mayor's party and partners, and campaign promises. A mayor at the term
limit is replaced by a new candidate. Losing is not game over: the winner's
AI mayor governs and forms a coalition with the parties closest to it, and
the player leads the opposition: voting, petitions, motions, the next
campaign.

**The AI mayor** moves municipal taxes each January halfway towards what
its party believes in, through the assembly when the ruleset requires,
and publishes its agenda (`MayorAgenda`: `build:park`,
`stance:growth:40`...) for systems that act for it. Opposition parties
table tax motions each March.

**The AI mayor builds on its agenda** (issue #317). `Scripting/AiMayorSystem`
acts on the second day of each month (a day after the month's service
assignment) while the player is in opposition, and does at most one thing,
ranked by `Core/Politics/MayorPlanner` (pure, tested in
`MayorPlannerTests`):

- A promised `build:social_housing` takes the residential building with the
  most households that is not social housing yet
  (`TakeIntoSocialHousingCommand`).
- Otherwise it puts up a public service building where homes go unserved.
  Every category the city runs, the scenario has unlocked and has a model on
  offer counts, except city-wide services (courts, cemeteries, sorting,
  waste) and contested projects. A category a `build:` promise is about
  (`park`, `school`, as `PromiseTags.ForService` names them) comes first
  whenever anyone goes unserved. Any other category needs a share of its
  clients unserved (`MayorPlanner.GapBp`: 20 % at the centre, less for a
  party for public services or growth, more for a low-tax one). Parks weigh
  more with the environment stance, schools with the social and growth
  stances. The building goes at the unserved home with the most unserved
  clients within half the type's range, on the first spot around it that
  passes the placement tool's site rules (map, protected areas, water,
  slope, nothing standing there, entrance on a road), facing the nearest
  road. The type is the smallest that takes them all, else the largest the
  city can pay. A low-tax party keeps a reserve after paying
  (`MayorPlanner.ReserveCents`).
- A category built for in the last 30 days, or with a building waiting in
  an open proposal, waits.

The commands go in as `GovernanceActors.Ai`, so the head office's
permissions and the money still apply. Public works within the mayor's own
tier are built at once. Above it the AI puts them to politics as the
mayor's party's proposal (`PublicWorks.Request`), and the approved copy
builds them when enacted. A building that goes up is posted to the timeline
and reported to promises like the player's. The system keeps no state:
everything it reads (the agenda, coverage, buildings and their build days,
proposals, the budget) is saved, so loads and replays decide the same.
**Roads, lines and the state** (issue #579, `Scripting/AiMayorWorks.cs`). A
promised `build:road` carries a dead end of the municipality's roads on,
straight ahead for 120 m, where the land is governed, dry, on the map and
clear of other roads (the first such end by position; `BuildRoadCommand`
with the default road). A promised `build:transit` opens a bus line from
the municipality's first bus depot through its nearest bus stops, each to
the next nearest, six at most, with two buses (`AddBusLineCommand`, through
politics as the mayor's works). Either takes the month's one action, before
services. A month with nothing of its own to build, it asks the state for a
service the state runs (a hospital, a police station) where homes go
unserved by it, one request a month and one waiting per category
(`LobbyForServiceCommand` as `GovernanceActors.Ai`).

**The national government** has its own position and elections every four
years. It gives the state's opinion, decides `by = "state"` matters, and
its economic line sets `TransferFactorBp` for state transfers.

**Lobbying the state and the state's budget** (issue #325,
`Core/Politics/Lobbying.cs`). The state's roads, railways and co-funding
are not the municipality's to decide: the mayor's office asks for them
(permission `politics.lobby`, which mayors hold through `politics.*`; out
of office the player cannot lobby) and the national government decides.

- *The state's budget* (`NationalGovernment.Budget`, `StateBudget`): what
  the state sets aside for the town each year, set on 1 January (or the
  first day played) as 4 million plus 1 500 per elector, times a factor of
  0.5 to 1.5 from the government's line (more for growth or public
  spending, less for low taxes: `10 000 + growth x 30 - economy x 20` bp).
  A new national government resets it to its own figure for the rest of the
  year, never below what was already granted. Unspent money is not
  carried over.
- *Requests* (`LobbyRequest`, `PoliticsWorld.RequestFromState`): **works**,
  a road or railway of the state's drawn with the road tool (pick it in the
  politics panel's state tab, or draw a state preset without the state's
  office: the tool's hint says "Click to ask the state for it"), with the
  share of the cost the city offers (paid when granted, budget line
  `cofunding:state_works`); and **co-funding** of the city's own projects
  of one kind (`PoliticsWorld.FundingTags`: roads, public transport, car
  parks and stops, water, utilities, social housing), the city paying at
  least 15 % of the whole (the panel offers 30 %, for 5 % or 20 % of the
  state's year). At most five wait at once, one per kind of co-funding.
- *Meetings*: once a month per request the mayor may meet the government
  about it, paid from the party's funds (10 cents an elector, at least
  100); the first three raise its rating.
- *The review*: on the first day of each quarter the state rates every
  request that has waited 30 days (`LobbyScore`): its agreement with what
  the request stands for, an eighth of its agreement with the mayor's
  party, 12 a meeting, the city's share (1 per 2 %), the mayor's approval
  (1 per 2.5 points from 50 %), 5 per quarter waited (up to 40), less half
  the share of this year's budget it would take. Best first, it grants
  those rated 0 or more while its money lasts and the city can pay its
  share; it turns down those under -25; and it shelves those still waiting
  after two years. Granted requests are news and give the mayor's party
  trust; refusals are news against it.
- *Granted* (`PoliticsWorld.LobbyGranted`, carried out by `PoliticsSystem`):
  works are built by the state (`StateWorksCommand`, from the rules, paid
  as the state's like any state road, totalled in
  `GameSession.StateRoadSpent`); co-funding is paid at once as a grant
  (`MunicipalBudget.AwardGrant`, line `grant:state_<tag>`) clawed back
  unless the whole project (state plus city) is reported spent on the tag
  within 24 months, like the rules' grants ([ECONOMY.md](ECONOMY.md)).
- *God mode*: the player is the state, and a request is granted at once,
  outside the budget's limit.
- *A service the state runs* (issue #579, `LobbyKind.Service`,
  `LobbyForServiceCommand`): a hospital, a police station, a court, at a
  place the mayor names, priced at its building cost. Granted, the state
  builds it (`StateServiceCommand`, from the rules, payload `state.service`
  while the request waits), runs it and pays for it; the city pays the share
  it offered.
- *The AI mayor's office* lobbies too (`RequestFromState(spec, aiMayor:
  true, ...)`, only while the AI holds the mayor's office): see "Roads,
  lines and the state" above.
- Commands: `LobbyForWorksCommand`, `LobbyForFundingCommand`,
  `LobbyForServiceCommand`, `LobbyMeetingCommand`, `WithdrawLobbyCommand`;
  the politics panel's state tab shows the budget, the offers and the requests.

- *A line of the state's grid* (issue #579, `LobbyKind.Grid`,
  `LobbyForGridCommand`): a line of a layer the ruleset gives the state (the
  transmission grid) between two points, priced at its line cost. Granted,
  the state builds it as its own (`StateGridCommand`, payload `state.grid`).
  A station of that grid (a substation, a plant on a layer the ruleset gives
  the state) is asked for the same way at its place (issue #608,
  `LobbyForGridFacilityCommand`, priced at its building cost; granted,
  `StateFacilityCommand`, payload `state.facility`). A solar plant's drawn
  site cannot be asked for.
- *From the tools* (issue #608, `Presentation/Tools/StateAsks.cs`): in a
  game with politics, for an office that lobbies but may not build it, a
  state road or railway preset, a variant of the state's grid and a service
  the state runs stay greyed but can still be taken up. The tool draws and
  checks them as the state would build them; a click builds nothing and
  leaves the line or place drawn, and the button by the hint, "Ask the state
  to build this" (`UI/Hud/StateAskHud.cs`), sends the matching command. The
  coin beside it is the share of the cost the city offers (issue #829,
  `StateAsks.ShareBp`): each click the next of none, 10, 25 and 50 %
  (`PoliticsWorld.OfferedSharesBp`), said on mouse-over; it is the request's
  `CityShareBp`, so it raises the state's rating and the city pays it if
  granted. The hint, the button and the request's card
  (`UI/Inspect/StateRequestInspector.cs`, which opens once asked and on a
  click on the ground within 40 m of where it was asked for) say how it
  stands (`PoliticsWorld.Progress` and `LobbyStatus`, issue #829: asked;
  accepted, the works not started or not possible; building, while the
  state's road works run, `WorksUnderWay` until `WorksEndDay`, from the
  days its construction takes; built; refused); the card meets the
  government, withdraws or objects. A marker over each place asked for and
  each project the state announced (`UI/Markers/StateRequestMarkers.cs`,
  `PoliticsWorld.MarkedRequests`: waiting, announced, building, or answered
  in the past year; the 24 nearest within 4 km) shows how it stands by its
  icon, its name and standing on mouse-over, and opens its card on a click.
  The tool search takes these entries up too, as the toolbar does
  (`HudSearchEntry.AsksState`). The notice that announces a project of the
  state's has "Object to it" in the timeline (`AnnouncedByNotice`). Not
  yet: asking for cables and pipes laid under roads, roundabouts, road
  grids or rebuilding a state road; a service, a grid line or a station
  goes from accepted to built at once (only road works have days).
- *What the works really cost* (issue #579): once a granted request's
  works are built (`StateWorksCommand`, `StateServiceCommand`,
  `StateGridCommand`, told their request by `PoliticsSystem`), the
  difference from the estimate is shared as the cost was
  (`PoliticsWorld.SettleStateCost`): the state's part comes off (or back
  onto) this year's money, the city pays (or gets back) its share on
  `cofunding:state_works`. Once per request.
- *The state's own projects* (issue #579, `Scripting/StateProjectSystem.cs`):
  about once in two years, on the third of a month, the state announces a
  service it runs where homes go unserved by it (`AnnounceStateProject`,
  stage `Announced`, news "The state plans ... here"). After 90 days
  (`StateProjectNoticeDays`) it goes ahead at the state's cost, unless the
  city objected (`ObjectToStateProjectCommand`, the mayor's office,
  `politics.lobby`) and the state's weighing (`StateProjectScore`: its own
  line on the project, less the objection's weight, which the mayor's
  meetings and approval add to, with a draw of its own) falls below 0: it
  drops the project, and the mayor's party gains trust. Not in god mode.
  Saved from politics version 7.

Not built yet: neighbouring towns do not compete for the same money.

**Cheats.** `TakeMunicipalityWithoutElection` keeps the player in office
whatever the result; god mode (`GodModeGovernment`) lets the player decide
what the state decides. The player's own `by = "state"` proposals pass at
once; others' wait for the player in the politics panel (approve or reject
as the state, `DecideAsStateCommand`), and a proposal waiting for the
state's opinion takes the player's (supports or objects,
`GiveStateOpinionCommand`). Both need `state.oversight` (issue #329); a
proposal the player leaves is settled by the national government when its
time runs out, as outside god mode.

**National assets** (issue #330). In god mode the player, as the state,
also buys and sells national assets, outside the political process (no
vote): `TransferNationalAssetCommand` (console `nationalassets`). Ownership in the
game is by kind, from the ruleset, so a deal moves a whole kind, as a
privatisation or a nationalisation does:

| Asset | Key | Needs |
| --- | --- | --- |
| A road class (trunk roads, motorways, any other) | `roads.<class>`: `roads.motorway` | `state.roads` |
| A kind of railway line | `rail.<kind>`: `rail.high_speed`, `rail.heavy` | `state.rail` |
| A utility layer (the high-voltage grid, power generation, gas transmission...) | `utilities.<network>.<part>`: `utilities.power.transmission` (`grid` for short) | `state.grid` |
| A public service | `services.<category>`: `services.health` | `state.services` |

The state is always one side: it sells what it holds to the municipality,
a region or a private company, or buys (takes over) what one of them
holds; two others never trade. `NationalAssets` (`Core/Politics`) keeps
who holds each traded kind, and the ruleset's owner queries ask it first
(`RoadCostRules.OwnerOf`, `RailRules.OwnerOf`, `UtilityLayerRule.Owner`,
whose ruleset value stays in `RulesetOwner`, `ServiceOwnership.OwnerOf`),
so from that tick everything follows the new holder: who may build,
change and remove it (motorways sold to the municipality need
`roads.build`, no longer `state.roads`; hospitals the state takes over need
`state.services`), and who pays its upkeep (the roads' upkeep is priced
again, a service's city share becomes the new owner's: all of it for the
municipality, half for a region, none for the state or a company). A
company holding a utility layer is outside supply, as the state is. A
municipal option in the ruleset (a municipal police) stays. Large dams
follow too: they are the state's while it holds both power generation and
the water sources.

The price is the player's, or by default the book value: half of what
building again what stands of it would cost (the roads or lines of the
class or kind, the layer's lines and facilities, the category's
buildings; `NationalAssetValuation`). The municipality pays it from its
budget when it buys (refused when it cannot afford it) and receives it
when it sells (line `property:national_assets`); a region or company pays
from outside. The state's side is the national treasury
(`NationalAssets.StateProceedsCents`), not the yearly budget the state
sets aside for the town (`StateBudget`, issue #325). Selling a kind back
to the holder the ruleset names clears it from the register. The deals and
holders are saved (`politics.national-assets`, [SAVES.md](SAVES.md)).

Not built yet: single assets (one motorway, one hospital) rather than a
whole kind; ports and airports, which the game does not have yet (their
key, `ports.<id>`, is refused until they come; their owner query should
ask `NationalAssets` the same way); car parks, depots and stations, which
follow their network's owner in `TransportRules`, not the rail kinds; a
panel (the console does it for now).

**Agreements with the neighbours and the region** (issue #336). The city
makes agreements with the summed neighbouring municipalities
(`NeighbourSet`, see [PEOPLE.md](PEOPLE.md)) and with the region
(partner 0) for shared services and projects. `AgreementBook`
(`Core/Politics/Agreements.cs`) keeps the agreements in force, the talks
under way and how each partner feels about the city. The kinds:

| Kind | Who provides | Negotiated | Money each month |
| --- | --- | --- | --- |
| Waste disposal | the city's landfill takes the neighbour's waste, or the neighbour's takes the city's | the price a tonne (about €60), for a number of tonnes a month (at most what the neighbour's residents make, or half of it when it takes the city's) | tonnes × price, to or from the city |
| Shared public transport | the city's lines serve the neighbour | the neighbour's share of the city's transit running costs (about 20 %, at most 50 %) | that share of last month's `transit:operations` and `transit:concessions` |
| Emergency cover | the city's fire engines and ambulances cover the neighbour, or the other way round | the fee a month (about €0.10 per resident covered) | the fee, to or from the city |
| Cost sharing | the neighbour co-pays what the city builds of one kind (roads, transport, utilities, services) | its share (about 25 %, at most 50 %) and a ceiling (at most €20 per resident of its own) | that share of last month's `construction:<kind>`, until the ceiling is paid |
| Regional co-funding | the region co-pays what the city builds of one kind | its share (about 40 %, at most 60 %) and a ceiling: the region's funds for the city are €50 per resident in all its agreements together | as cost sharing |

Electricity and water are traded with their own contracts (`trade`, see
[design/NETWORKS.md](design/NETWORKS.md)). Partners together never pay
more than all of a month's construction of a kind or of the running costs.
Each payment goes on the budget line `agreement:waste`, `agreement:transit`,
`agreement:emergency`, `agreement:cost_sharing` or `agreement:regional`.
Terms run 6 to 120 months; one agreement of a kind and side (and kind of
construction) with a partner at a time. A neighbour governed with the city
(issue #305) needs none.

Negotiation: each partner has a limit for each kind, the best terms for
the city it still signs: the ordinary price or share, moved by its own lean
(drawn from the game seed, up to 5 % either way) and by its relations with
the city (0 to 100, starting at 40 to 60; each point away from 50 moves it
0.2 %). It opens 25 % worse for the city. The player proposes terms
(`NegotiateAgreementCommand`): within the limit the partner accepts;
otherwise it counters, a third of the way from its opening to its limit
each round, its limit at the third; a fourth proposal it cannot take breaks
the talks off for six months. A proposal for more than it can take is
countered with its most. Proposing the counter-proposal's terms is
accepting it. Each answer goes to the timeline (area Politics).
Relations move with what the city does: +2 for signing, +5 for a term
served to the end, -15 for ending one early (`EndAgreementCommand`), -3 for
talks broken off. Neighbours also come to the city: each, in about three
years out of ten, proposes waste disposal, emergency cover or shared
transport at its opening terms for two years, which stands for two months.

Accepted terms then need the city's own approval, decision kind
`agreement` (tiered by what the agreement is worth over its term: what it
pays or brings in, the ceiling of a share; nothing for shared transit):
the default ruleset has the mayor sign up to €1 000 000 and the assembly
above, Portugal the assembleia (contratos interadministrativos), France
the conseil municipal. Where it goes to a vote, the proposal carries a
`SignAgreementCommand` that signs once enacted, if the partner still
would: relations may have fallen meanwhile. `AgreementSystem`
(`Simulation/Economy`) settles each month's money once the economy closes
the month, ends the agreements whose term is over and brings the
neighbours' own proposals. Saved in `politics.agreements`
([SAVES.md](SAVES.md)); the console command `agreements` lists, proposes,
accepts and ends them ([COMMANDS.md](COMMANDS.md)); the permission is
`politics.agreements` (the mayor's `politics.*`).

**Waste taken acts** (issue #579). Each month the waste the city agreed to
take (`AgreementBook.WasteTonnes(CityProvides)`) goes into the city's own
waste facilities as its trucks' loads do (`WasteFacilities.Accept`):
recycling, composting and burning take their share and the landfills fill
with the rest; the partner's lorries bring it, so no haul is the city's,
and what finds no room is exported in bulk at the city's cost.

**Waste sent acts too** (issue #579): what the city agreed to send a
partner's landfill is taken off its own landfills each month, the fullest
first (`WasteFacilities.SendAway`).

**Shared transit by the lines that serve the partner** (issue #579): a
partner pays its share of the running costs of the city's lines that reach
it (a stop on its land or within 500 m of it, `AgreementSystem.ServedPermille`),
not of every line; a partner the territory draws no shape for counts all of
them.

Emergency vehicles do cross the
boundary: dispatch never filtered by municipality, and on an emergency run they
stay agents on a neighbour's land, keeping their priority there (traffic, #579).
Neighbours do not end agreements themselves, and their own elections do not
change their stance. No panel yet (the console does it for now).

## Policies

Issues #318 (format, scope and reactions) and #319 (the first set). A
policy is a rule the municipality puts in force across the town or in one
district, through politics, that residents feel while it holds.

| Where | What |
| --- | --- |
| `Core/Politics/Policies/PolicyDefinition.cs` | The definition: id, name, scopes, decision kind, mechanism, value, stance, effects |
| `Core/Politics/Policies/PolicyDefaults.cs` | The first set, and what each mechanism accepts (`LimitsOf`) |
| `Core/Politics/Policies/PolicyReader.cs` | Reads and checks a package's `policies` file (plain .NET, tested) |
| `Core/Politics/Policies/PolicyCatalog.cs` | The definitions by id; `PolicySession` (catalogue and book of the running game) |
| `Core/Politics/Policies/PolicyBook.cs` | What is in force: (id, district, value, since), and the filters neighbourhoods put up |
| `Core/Politics/Policies/PolicyEffects.cs` | What the book means for each mechanism; `PolicyOpinion`, `PolicyTaxZones` |
| `Core/Politics/Policies/PolicyRequests.cs` | The proposals that enact, change and repeal |
| `Core/Politics/Policies/LowTrafficPlan.cs` | Where a low-traffic neighbourhood's filters go |
| `Commands/PolicyCommands.cs` | `EnactPolicyCommand`, `RepealPolicyCommand`, `PolicyMechanisms` |
| `Scripting/PolicyContent.cs` | Loads the packages' policy files when a game starts |
| `Core/Saving/PolicySaveSection.cs` | Section `politics.policies` |
| `UI/Console/PolicyConsole.cs` | The `policy` console command |

**The first set.** All are data (`PolicyDefaults`); a package can replace
any by id.

| Id | Policy | Where | Value | Decided as | Mechanism |
| --- | --- | --- | --- | --- | --- |
| `speed_limit` | Lower speed limit | town or district | 20 to 40 km/h (30) | `policy` | Local streets and collectors keep to it; arterials and faster, footways, railways and the state's roads keep theirs. The lanes are built with the lower limit (`LaneNetworkSystem.WithSpeedPolicy`); the road keeps its own, which comes back on repeal |
| `parking_charges` | Parking charges | district | €0.50 to €5 an hour (€1.50) | `fees` | The district's kerb charge (issue #183, `ParkingZoneRules.WithPolicies`) |
| `parking_time_limit` | Parking time limit | district | 30 to 480 min (120) | `policy` | The district's time limit on its kerbs (#183) |
| `residents_parking` | Residents' parking permits | district | residents park free, or residents only | `policy` | The district's permit scheme (#183); the stricter of the policy's and the district's own |
| `district_property_tax` | Property tax by district | district | -50 % to +50 % of the rate (+10 %) | `tax_rate` | Property taxes on homes and premises in the district (`EconomyServices.TaxZones`), kept within the tax's legal range; the state's taxes are left alone |
| `lorry_ban` | Heavy-traffic ban | district | no through lorries, or no lorries | `policy` | Lane permissions (issue #167, `LorryBans.DistrictBan`); the state's roads stay open |
| `low_traffic` | Low-traffic neighbourhood | district | bollards or bus gates | `policy` | Modal filters on the district's local streets (issue #168), placed by `LowTrafficPlan` |
| `ride_hailing_cap` | Ride-hailing cap | town or district | 0 to 50 cars per 10 000 residents (10); 0 bans | `policy` | Mechanism `ride_hail_cap` (issue #422): the drivers online never pass it; a district's own cap or ban holds for trips starting there (`PolicyEffects.OnDemandAt`) |
| `ride_hailing_levy` | Ride-hailing levy | town | €0.25 to €5 a trip (€1) | `fees` | Mechanism `ride_hail_levy`: paid by every ride-hailing and robotaxi trip, in the fare, to `fee:on_demand_mobility` |
| `autonomous_vehicles` | Self-driving vehicles | town or district | banned, with a safety operator, driverless (driverless) | `policy` | Mechanism `autonomous_vehicles` (issue #423): robotaxis, self-driving line vehicles (offered only when not banned city-wide) and private self-driving cars parking themselves (driverless only) |
| `car_share_licence` | Car sharing licence | town | €0 to €2 000 a car a year (€300) | `fees` | Mechanism `car_share_licence` (issue #424): paid daily by the schemes for their cars |
| `car_share_zone` | Free-floating car sharing zone | district | on or off | `policy` | Mechanism `car_share_zone`: free-floating shared cars may be taken and left in the district |

Speed limits, parking rules, property taxes and lorry bans read the book
where they apply, so they follow it at once (and after a load); the lanes
are rebuilt when a speed or lorry policy changes, and while one is in force
in a district, when the districts are repainted. A low-traffic
neighbourhood puts its filters up when enacted: every node where a local
street of the district meets another road (a collector, a main road, a
street outside) is an entry; each junction belongs to the entry nearest it
along the local streets, and a street between junctions of two entries gets
a filter at its farther end. No route then crosses the neighbourhood, and
every street is still reached by car from one side. Filters the city had
already put up are left as they are; the policy notes the ones it put up
(saved) and takes down only those, where they are still as it left them,
when repealed or changed. A one-way street cannot take a filter and is left
open. Streets built after the policy are not filtered until it is enacted
again with another value or repealed and enacted.

**Scope.** A definition says whether it may hold across the town, in a
district, or both (a mechanism may allow only districts). A policy can be in
force city-wide and in some districts at once: a district's own entry holds
there. Deleting a district repeals its policies (no vote: there is nothing
left to decide), so a new district with its number starts clean.

**Enactment.** `EnactPolicyCommand(id, district, value)` and
`RepealPolicyCommand(id, district)` (permission `politics.propose`) go
through `PoliticsSession.Gate` under the policy's decision kind (`policy`
unless it names another). What the rules refuse anyway (no such policy or
district, the wrong scope, a value out of range, the same value already in
force, a repeal of what is not in force) is refused at once. Otherwise the
ruleset's `approvals` decide: in the default rules the assembly votes, in
Portugal the assembleia (municipal regulations), in France the maire
decides alone (traffic and parking are the maire's police powers);
parking charges are decided as fees and property tax by district as tax
rates. The approved copy is carried out when enacted (payloads
`politics.policy.enact` and `politics.policy.repeal`, kept by saved games;
the effect `policy` / `enact:id@district` with the value carries it out if
the payload is lost). A changed value is proposed like a new policy, felt as
the difference.

**Reactions.** Proposing: a district's policy is a local matter. Its
residents weigh it as neighbours of a project (`LocalImpactBp` over the
district's area, from its middle to its farthest corner), the rest of the
town by the policy's `town` effects; a city-wide one is weighed by everyone
with its `residents` effects. So petitions, protests, votes and referendums
follow as for any proposal. In force: every household living where a policy
holds feels its `residents` effects in its satisfaction with each topic
(`IPolicyOpinion`, `PoliticsServices.Policies`), added to what its life is
like and reached an eighth of the way a week, at most 30 points either way
in all. Effects are given at the default value and scale with the distance
from `neutral` (twice as strong at most; a choice is felt as given). A
lower speed limit makes streets quieter and safer and commutes a little
longer; an LTN much quieter and safer and car trips longer; a district tax
rise is felt in taxes.

**The format.** A package lists files under `policies` in its manifest
(`policies = ["policies/transport.lua"]`). Each returns a table:

```lua
return {
  policies = {
    {
      id = "quiet_streets",               -- lower case; a built-in's id replaces it
      name = "Quiet streets",             -- English, translated when shown
      description = "Twenty is plenty on residential streets.",
      category = "traffic",
      scopes = { "district" },            -- "city", "district" or both (default: what the mechanism allows)
      decision = "policy",                -- the ruleset's approvals kind (default "policy")
      mechanism = "speed_limit",          -- none (default), speed_limit, parking_charge, parking_time_limit,
                                          -- residents_parking, property_tax, lorry_ban, low_traffic
      value = { default = 20, min = 20, max = 30, step = 10, neutral = 50, unit = "km/h" },
      -- or a choice: value = { choices = { "Bollards", "Bus gates" }, default = 1 } (values from min, default 1)
      stance = { economy = 0, environment = 40, growth = -10, social = 10 },  -- -100 to 100
      residents = { noise = 12, safety = 12, commute = -6 },  -- satisfaction points (-50 to 50) where it holds
      town = { safety = 2 },                                -- what the rest of the town expects, when proposed
      asset_dates = { "core.europe-vehicles/diesel-bus = never" },  -- city-wide policies only
    },
  },
}
```

Topics: `commute`, `housing`, `services`, `pollution`, `noise`, `safety`,
`jobs`, `taxes`. Values are in the mechanism's unit: km/h, cents an hour,
minutes, per cent of the tax rate, or the choice's number. Each mechanism
keeps values to what it can carry out (`PolicyDefaults.LimitsOf`: speed 10
to 130 km/h, charge up to €20, time limit 15 min to a day, tax -100 % to
+200 %). A policy with mechanism `none` changes only opinion and, with
`asset_dates`, which assets can be built or bought (`SetAssetDateOverridesCommand`,
source `Policy`, while in force: see [ASSETS.md](ASSETS.md)). Anything wrong
stops the file loading, with a message naming the place.

**Saved games.** Section `politics.policies` (version 1, Order 26): the
policies in force (id, district, value, the day enacted) and the filters
each neighbourhood put up. Definitions come from the packages; a policy no
package defines any more is dropped with a warning. A save without the
section has none in force.

**For other systems.** Read `PolicySession.Book` with `PolicyEffects` (the
district of the place you are about, 0 for none); to add a mechanism, add it
to `PolicyMechanism` (append only) and `PolicyDefaults.LimitsOf`, read it
where it applies, and stamp what you build from it with the book's
`Revision` or a stamp of your own (`PolicyEffects.SpeedCapStamp`).

Not built yet: a policies panel (the console's `policy` does it for now),
policies by time of day, the AI mayor and the opposition proposing
policies, a low-traffic neighbourhood following streets built after it,
and parking and tax policies across the whole town (the town's own charge
and tax rates do that).

## For other systems

| You want | Call |
| --- | --- |
| A decision that may need a vote | `PoliticsSession.Gate(request, out proposal)`: true means go ahead now; otherwise carry it out on `PoliticsWorld.Enacted` (or put an `ISimCommand` in `Payload`: `PoliticsSystem` enqueues it when enacted) |
| Voters of your own instead of the city's households | `PoliticsSession.Services.Voters = new YourVoters()` (`IVoterDirectory`) before the first tick; `HouseholdVoters.Make` turns a household's facts into a `VoterHousehold` |
| City figures | `PoliticsSession.Services.City` (`ICityReadings`); the default reads the ruleset statistics `money`, `debt`, `unemployment_rate` and the tax rates |
| Report a failure | `PoliticsSession.Current?.ReportFailure(FailureKind.CostOverrun, name, budgetCents, actualCents)` |
| Report a build promises may be about | `PoliticsSession.Current?.ReportBuilt(PromiseTags.Park)` (also `Transit`, `SocialHousing`, `School`, `Road`; `PromiseTags.ForService(category)` and `ForRoad` map what was built) |
| Report an outage | `PoliticsSession.Current?.ReportOutage(OutageKind.Power, buildingsWithout, buildings)` after each solve (the utility system does) |
| Who governs | `PoliticsSession.Current.PlayerIsMayor`, `MayorParty`, `MayorAgenda` |
| Proposals | `Proposals`: the open ones and those settled in the last 365 days (`SettledWindowDays`), by id; `OpenProposals`: the open ones, indexed by id (one settled since the last day may still be there: check `IsOpen`); `SettledHistory`: the latest 200 settled before that (`MaxSettledHistory`, issue #560); `Proposal(id)` finds any of them. Saved from politics version 6 |
| Show a panel in the HUD | `HudRegistry.Register(new HudPanel { Id, Root })` (see [UI.md](UI.md)) |

**The electorate is the city's households** (issue #314). On the first tick
`PoliticsSystem` replaces the stand-in (`StubVoters`, now only for tests
and tools) with `PeopleVoters` (`Simulation/People/PeopleVoters.cs`): every
household of the people model, in id order, turned into a `VoterHousehold`
by `HouseholdVoters.Make` (`Core/Politics/HouseholdVoters.cs`, plain C#). A
mod that set voters of its own keeps them. What each field is made from:

| Field | From |
| --- | --- |
| `Electors` | Members aged 18 or more (`HouseholdVoters.VotingAge`); children do not vote, the homeless do |
| `AgeYears`, `Education`, `Religious` | The adults: the oldest, the best educated, religious when at least half are (the members' when there are no adults) |
| `MonthlyIncomeCents`, `CommuteMinutes` | The household's income and commute of last month |
| `OwnsHome` | Its deed (`HomeSalesOps.OwnsHome`; older saves: an owner-occupied building) |
| `HousingCostShareBp` | Last month's rent, or an owner's upkeep and mortgage instalment, over income (all of it with no income); the homeless read 100 % |
| `ServiceAccessBp` | Quality of life at the home from the city's services (`CityMarkets.Life`), 50 = 5 000 |
| `PollutionBp` | 1 000, plus air pollution's health penalty at home (15 is 10 000), plus 300 a point of sewage, spills, floods and polluted water |
| `NoiseBp`, `CrimeBp` | 1 000 (crime 500) plus the quality penalties of traffic noise and crime at home (25 is 10 000); a private security firm takes its share of crime away |
| `Unemployed` | Members looking for work |
| `LocalTaxCents` | Every municipal fee, and the municipality's share of the local income tax on each wage (`LocalTaxBill`, from `EconomySession.Current`; nothing without an economy) |

All of these are the whole-number penalties the households' own month
uses, read on the main thread in household id order, so every machine
sees the same electorate; households of one building share one reading.
Households that leave take their opinions and votes with them; newcomers
form theirs when they are first read. A new game starts with no electors
until people move in (the first election's seats are drawn from at least
1 000). Saves: politics version 4 marks opinions as the real households';
a save made before it held the stand-in's invented households, whose ids
would pass for real ones, so their opinions are dropped on load and the
households form theirs afresh the next day.

Not yet: property tax on owner-occupied homes is not charged by the economy
(`HomeAssessedValueCents` is 0), so it is not in the households' taxes;
nationality (foreign residents' votes) is not modelled; households on a
governed neighbour's land vote with the city (the people model does not
look at territory).

Player tax changes (`SetTaxRateCommand`) already go through politics: with
the default rules the assembly votes on them, and the approved copy applies
when the vote passes. Scripts set taxes directly (they are the rules).

Other player decisions go through the same gate (`PoliticalGate`), each
under the ruleset's `approvals` for its kind; `PlayerRequests` builds the
proposals:

| Command | Kind | Default | Portugal | France |
| --- | --- | --- | --- | --- |
| `SetTaxRateCommand` | `tax_rate` | assembly | assembleia | conseil municipal |
| `SetFeeCommand` | `fees` | mayor | assembleia | conseil municipal |
| `SetTransitFaresCommand` (public transport fares and fare zones, [TRANSIT.md](TRANSIT.md); refused at once where another level runs the buses or out of range) | `fees` | mayor | assembleia | conseil municipal |
| `SetBudgetSharesCommand` (budget shares per department, [ECONOMY.md](ECONOMY.md); stopping the shares is not put to a vote) | `budget` | assembly | assembleia | conseil municipal |
| `TakeLoanCommand` | `loan` (by the amount borrowed) | mayor up to 1 000 000, then the assembly | assembleia | conseil municipal |
| `AddBusLineCommand` (bus, tram and train lines) | `transit_line` | mayor | câmara | maire |
| `PlaceServiceBuildingCommand`, `PlaceUtilityFacilityCommand` (what the city pays; not contested projects, issue #323, `PublicWorks`) | `works` (by the cost) | mayor up to 5 000 000, then the assembly | presidente up to 149 639,37, then the câmara | maire up to 216 000, then the conseil municipal |
| `AppointCommand`, `DismissCommand` (offices that need a vote, [GOVERNANCE.md](GOVERNANCE.md)) | `office_appointment`, `office_dismissal` | mayor | mayor | conseil municipal |
| `NegotiateAgreementCommand` (an agreement the partner accepted, issue #336, "Agreements with the neighbours and the region" above) | `agreement` (by what it is worth over its term) | mayor up to 1 000 000, then the assembly | assembleia | conseil municipal |
| `RequestExtractionPermitCommand` (an environmental permit for a quarry, clay pit, mine, oil and gas field or geothermal wells, issue #136, `ExtractionPermits.Request`; always contested, so a challenge window follows approval; see [GEOLOGY.md](GEOLOGY.md#environmental-permits)) | `environmental_permit` | assembly, 30 days' consultation | câmara, 30 days' consultation, the state's opinion | state, 30 days' consultation |

Where the mayor decides alone the command is carried out at once. Otherwise
it becomes a proposal (the command's `Proposed` is set) and its approved
copy (`AsApproved()`) is carried out when enacted. A loan or fee the rules
would refuse anyway (over the debt limit, outside the fee's range) is
refused at once instead of being proposed; a loan is checked against the
debt limit again when it is carried out. Approved copies and commands made
in the scenario editor never ask. In god mode a kind the state decides is
the player's alone, as for every proposal (`PlayerActsAsState`).

Every one of these commands is an `IProposalPayload`, so a proposal still
open when the game is saved keeps its approved copy and carries it out when
enacted after the load: a line proposed before a save opens once approved
after it, an appointment put to the vote is made. A loan or fee proposal
also carries its `Effect` (`loan`: the amount, and the years as the target;
`fees`: the fee id and amount; `budget`: the shares as
`roads=2500,transport=2500,...` and their sum), as a tax change does, which is what is
carried out when its payload could not be read back.

**Selling municipal property** (`sell_land`, issue #579,
`SellPropertyCommand`, `Core/Zoning/LandSale.cs`): a building the
municipality owns outside its social housing stock (one it expropriated),
with its plot, goes to a private landlord at its value (its floor and plot
as expropriation pays for them, less the procedure's cost). Its price picks
the ruleset's `sell_land` tier (the default rules: the mayor up to 500 000,
then the assembly); the approved copy (payload `buildings.sell`) sells it
once enacted. The price goes to the budget's `sale:property` line; the
tenants stay, paying their new landlord. Planning's permission
(`planning.land_use_plan`).

**Saved games.** The `politics` section (`Scripting/PoliticsSaveSection.cs`)
writes the whole state with `PoliticsWorld.Write`: parties, seats, the
coalition, proposals, promises, elections, the news and every household's
opinion. A load keeps the bytes in `PoliticsSession.PendingLoad` until the
game's first tick, when `PoliticsSystem` rebuilds politics under the loaded
ruleset.

A proposal's `Payload` is saved, while the proposal is open, when it is an
`IProposalPayload` (`Core/Politics/ProposalPayloads.cs`): a stable
`PayloadId` ("transport.line") and `WritePayload(BinaryWriter)`. It is read
back by the static method marked `[ProposalPayloadReader("transport.line")]`
(`object Read(BinaryReader)`, found in any assembly, so C# mods can add
theirs) or one registered with `ProposalPayloads.Register`. The player's
commands are: `rules.tax_rate`, `economy.loan`, `economy.fee`,
`transport.line`, `governance.appoint`, `governance.dismiss`,
`governance.resign`, `governance.delegate`, `geology.extraction_permit` and `politics.agreement`. Any other payload is not
saved, and one whose reader is gone (a mod was removed) loads as null with a
warning (`PoliticsWorld.LoadWarnings`, posted to the timeline). When enacted,
`PoliticsSystem` carries out the payload if there is one, and only
otherwise the `Effect` (tax rates, loans, fees), never both. So a system
whose payload is not an `IProposalPayload` should also give an `Effect` or
watch `Enacted` for the proposal's id. Change the layout? Bump
`PoliticsWorld.SaveVersion` (the section's version) and read the old one:
version 1 had no payloads (they are written last; the section upgrades
version 1 bytes by adding an empty list).

Who may act is decided by the government hierarchy
([GOVERNANCE.md](GOVERNANCE.md)): the player's office follows who wins the
election, and out of office the player keeps only politics.

Lobbying the state: see "Lobbying the state and the state's budget" above.
