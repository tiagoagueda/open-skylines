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
| `Core/Politics/Stubs.cs` | Stand-ins until those systems plug in, and `SimpleRules` for tests |
| `Scripting/RulesetPolitics.cs` | `IPoliticalRules` over the ruleset in force |
| `Scripting/PoliticsSystem.cs` | Starts politics on the first tick, steps it each calendar day, posts its news, carries out what it enacts |
| `Commands/PoliticsCommands.cs` | Player actions, and `PoliticalGate` for decisions that need a vote (taxes, fees, loans, transit lines) |
| `UI/Politics/PoliticsHud.cs` | The politics panel (toolbar button, key P) |
| `Tests/EditMode/PoliticsModelTests.cs` | Model tests; run in Unity and with `dotnet test DotNet/OpenSkylines.Pure.sln` |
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

**Local opposition.** A proposal with a place and a radius has effects
per topic on neighbours and on the whole town. Households near a landfill
oppose it much more than the rest. When a third of the neighbours (or 40 %
of the town) are against, residents start a petition; signatures grow
daily. A delivered petition (2 % of electors) extends the consultation by
15 days; 8 % forces a referendum where the ruleset allows one. Furious
neighbours protest, which delays the decision a week each time (three at
most). Opposition near the mayor's projects lowers approval there.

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
Kept promises add trust, broken ones cost trust and are scandals. Promises
of parties that do not govern lapse. Coalition agreements are promises
too: a partner's price for joining is its top goal, and breaking it makes
the partner leave.

**Scandals.** There is no corruption to exploit. Scandals come only from
real failures other systems report with `ReportFailure`: a cost overrun of
25 % or more, a delay of 50 % or more, a disaster handled poorly, or a
broken promise. A big one lets the opposition table a motion of no
confidence when it holds the seats; if it passes, the largest party that
voted for it takes the office.

**Bankruptcy** (issue #306). When the municipality has been insolvent for
three months and the player has not accepted bankruptcy, the largest party
outside the government with seats moves to declare it (an AI mayor's
office does when the player is in opposition), at most once a year
(`PoliticsWorld.BankruptcyMover`, `PlayerRequests.Bankruptcy`, kind
`bankruptcy`). It is decided under the ruleset's `bankruptcy` approvals;
where the ruleset has none, the mayor's body votes on a motion from outside
the mayor's side. Enacted, the state takes over the finances (see
[ECONOMY.md](ECONOMY.md), "Insolvency and bankruptcy").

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

**The national government** has its own position and elections every four
years. It gives the state's opinion, decides `by = "state"` matters, and
its economic line sets `TransferFactorBp` for state transfers.

**Cheats.** `TakeMunicipalityWithoutElection` keeps the player in office
whatever the result; god mode (`GodModeGovernment`) lets the player decide
what the state decides.

## For other systems

| You want | Call |
| --- | --- |
| A decision that may need a vote | `PoliticsSession.Gate(request, out proposal)`: true means go ahead now; otherwise carry it out on `PoliticsWorld.Enacted` (or put an `ISimCommand` in `Payload`: `PoliticsSystem` enqueues it when enacted) |
| Real households instead of the stand-in | `PoliticsSession.Services.Voters = new YourVoters()` (`IVoterDirectory`); fill what you know of each household's life |
| City figures | `PoliticsSession.Services.City` (`ICityReadings`); the default reads the ruleset statistics `money`, `debt`, `unemployment_rate` and the tax rates |
| Report a failure | `PoliticsSession.Current?.ReportFailure(FailureKind.CostOverrun, name, budgetCents, actualCents)` |
| Report a build promises may be about | `PoliticsSession.Current?.ReportBuilt("park")` (also `transit`, `social_housing`, `school`, `road`) |
| Who governs | `PoliticsSession.Current.PlayerIsMayor`, `MayorParty`, `MayorAgenda` |
| Show a panel in the HUD | `HudRegistry.Register(new HudPanel { Id, Root })` (see [UI.md](UI.md)) |

Until the people model plugs in, the stand-in electorate invents
households (as many as the `households` statistic, or 1 500 when nothing
provides it) with steady lives, so politics can be played and tested.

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
| `AppointCommand`, `DismissCommand` (offices that need a vote, [GOVERNANCE.md](GOVERNANCE.md)) | `office_appointment`, `office_dismissal` | mayor | mayor | conseil municipal |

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

Not gated yet, for want of a command: `sell_land` (the game cannot sell
municipal land yet).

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
`governance.resign` and `governance.delegate`. Any other payload is not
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

Not built yet: agreements with neighbouring municipalities, lobbying the
state.
