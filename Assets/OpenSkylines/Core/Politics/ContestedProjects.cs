using System;
using System.Collections.Generic;
using OpenSkylines.Core.Economy;

namespace OpenSkylines.Core.Politics
{
    /// <summary>
    /// Projects that need the consent of those affected (issue #315): a
    /// landfill, a coal or nuclear power plant, a large sewage works.
    /// The ruleset lists them (<c>contested_projects</c>,
    /// <see cref="IPoliticalRules.ContestedProjects"/>); building one puts a
    /// <see cref="Decisions.ContestedProject"/> proposal to the approvers the
    /// ruleset names for that kind (public consultation, the assembly or a
    /// local referendum, then a possible court challenge), and the project is
    /// built from the approved copy of the player's command once it is enacted.
    ///
    /// A project is named "family:id":
    /// <list type="bullet">
    /// <item><c>service:&lt;service type id&gt;</c>, a public service building ("service:garbage.landfill");</item>
    /// <item><c>utility:&lt;facility type id&gt;</c>, a utility facility ("utility:power.coal").</item>
    /// </list>
    /// Mods may add families of their own. A ruleset entry matches a
    /// project's name exactly, or every name it starts with when it ends in
    /// <c>*</c> ("utility:power.gas_*"). Dams have their own rule
    /// (<c>Core.Terrain.DamApproval</c>) and quarries and mines their
    /// environmental permits (<c>Core.Geology.ExtractionPermits</c>, issue #136);
    /// both go through <see cref="PoliticsSession.Gate"/> as these do.
    /// Pure; one mechanism for every system that builds something contested.
    /// </summary>
    public static class ContestedProjects
    {
        public const string Service = "service:";
        public const string Utility = "utility:";

        /// <summary>The list a ruleset gets when it says nothing (and <see cref="SimpleRules"/>).</summary>
        public static readonly string[] Defaults =
        {
            "service:garbage.landfill",
            "utility:power.coal",
            "utility:power.nuclear",
            "utility:power.waste_to_energy",
            "utility:sewage.treatment_large",
        };

        /// <summary>The project name of a public service type.</summary>
        public static string OfService(string serviceTypeId) => Service + (serviceTypeId ?? string.Empty);

        /// <summary>The project name of a utility facility type ("power.coal"; a package prefix "pkg/" is dropped).</summary>
        public static string OfUtility(string facilityTypeId) => Utility + Bare(facilityTypeId);

        /// <summary>Whether <paramref name="project"/> is on <paramref name="list"/>.</summary>
        public static bool Matches(IReadOnlyList<string> list, string project)
        {
            if (list == null || string.IsNullOrEmpty(project))
            {
                return false;
            }

            for (int i = 0; i < list.Count; i++)
            {
                string entry = list[i];
                if (string.IsNullOrEmpty(entry)) continue;
                if (entry[entry.Length - 1] == '*')
                {
                    if (project.StartsWith(entry.Substring(0, entry.Length - 1), StringComparison.Ordinal)) return true;
                }
                else if (string.Equals(entry, project, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Whether the running game's ruleset makes <paramref name="project"/>
        /// contested. False when no politics runs (no ruleset, before the
        /// first day): nothing to consent then.
        /// </summary>
        public static bool Listed(string project)
        {
            PoliticsWorld w = PoliticsSession.Current;
            return w != null && Matches(w.Rules.ContestedProjects, project);
        }

        /// <summary>
        /// Asks for consent to build <paramref name="request"/>'s project when
        /// the ruleset lists <paramref name="project"/>. True when the caller
        /// may build now: not listed, no politics running, or approved at once
        /// (the ruleset leaves the kind to the mayor). False when it went to
        /// politics as <paramref name="proposal"/>: the request's payload is
        /// carried out once enacted. <paramref name="request"/> is only built
        /// when it is needed.
        /// </summary>
        public static bool Consent(string project, Func<ProposalRequest> request, out Proposal proposal)
        {
            proposal = null;
            if (request == null || !Listed(project))
            {
                return true;
            }

            return PoliticsSession.Gate(request(), out proposal);
        }

        /// <summary>
        /// The proposal for a contested project: <paramref name="nameEnglish"/>
        /// (translated when shown) built at (<paramref name="x"/>,
        /// <paramref name="z"/>) for <paramref name="costCents"/>, whose
        /// neighbours are those within <paramref name="radiusM"/> (at least
        /// 500 m). Its sides for and against come from what kind of project it
        /// is (<see cref="Profile"/>). <paramref name="payload"/> is the
        /// command that builds it once enacted (an <see cref="IProposalPayload"/>,
        /// so saved games keep it).
        /// </summary>
        public static ProposalRequest Request(int sponsor, string project, string nameEnglish, long costCents, float x, float z, int radiusM, object payload)
        {
            Profile(project, out Ideology stance, out int[] city, out int[] local);
            return new ProposalRequest
            {
                Kind = Decisions.ContestedProject,
                Title = "Build a contested project: {0}",
                TitleArgs = new object[] { new LocalText(string.IsNullOrEmpty(nameEnglish) ? Bare(project) : nameEnglish) },
                CostCents = Math.Max(0, costCents),
                HasLocation = true,
                Location = new MapPoint((int)Math.Round(x), (int)Math.Round(z)),
                RadiusM = Math.Max(500, radiusM),
                SponsorParty = sponsor,
                Stance = stance,
                CityImpactBp = city,
                LocalImpactBp = local,
                Contested = true,
                Payload = payload,
            };
        }

        /// <summary>
        /// What a contested project does for the town and to its neighbours,
        /// and where it pushes the town, by what its name says it is: waste
        /// (landfill, incineration), fossil or nuclear power, sewage works,
        /// prisons, or anything else. Deterministic.
        /// </summary>
        public static void Profile(string project, out Ideology stance, out int[] city, out int[] local)
        {
            city = new int[Topics.Count];
            local = new int[Topics.Count];
            string p = project ?? string.Empty;
            if (Has(p, "landfill") || Has(p, "waste") || Has(p, "incinerat"))
            {
                city[(int)Topic.Services] = 700;
                local[(int)Topic.Pollution] = -2_500;
                local[(int)Topic.Noise] = -800;     // the lorries
                stance = new Ideology(0, -30, 10, 0);
            }
            else if (Has(p, "nuclear"))
            {
                city[(int)Topic.Services] = 900;
                city[(int)Topic.Jobs] = 500;
                city[(int)Topic.Safety] = -400;
                local[(int)Topic.Safety] = -2_500;
                local[(int)Topic.Jobs] = 600;
                stance = new Ideology(0, -20, 40, 0);
            }
            else if (Has(p, "coal") || Has(p, "gas") || Has(p, "oil") || Has(p, "biomass"))
            {
                city[(int)Topic.Services] = 700;
                city[(int)Topic.Jobs] = 300;
                city[(int)Topic.Pollution] = -600;
                local[(int)Topic.Pollution] = -3_000;
                local[(int)Topic.Noise] = -600;
                stance = new Ideology(0, -50, 30, 0);
            }
            else if (Has(p, "sewage"))
            {
                city[(int)Topic.Services] = 600;
                city[(int)Topic.Pollution] = 400;   // cleaner rivers
                local[(int)Topic.Pollution] = -1_500;   // the smell
                stance = new Ideology(0, 10, 10, 0);
            }
            else if (Has(p, "prison"))
            {
                city[(int)Topic.Safety] = 600;
                local[(int)Topic.Safety] = -1_500;
                stance = new Ideology(0, 0, 10, -20);
            }
            else
            {
                city[(int)Topic.Services] = 500;
                local[(int)Topic.Pollution] = -1_500;
                local[(int)Topic.Noise] = -500;
                stance = new Ideology(0, -20, 20, 0);
            }
        }

        static bool Has(string project, string word) => project.IndexOf(word, StringComparison.Ordinal) >= 0;

        /// <summary>An id without its package ("pkg/power.coal" is "power.coal") or its family.</summary>
        static string Bare(string id)
        {
            if (string.IsNullOrEmpty(id)) return string.Empty;
            int slash = id.LastIndexOf('/');
            string s = slash >= 0 ? id.Substring(slash + 1) : id;
            int colon = s.IndexOf(':');
            return colon >= 0 ? s.Substring(colon + 1) : s;
        }
    }
}
