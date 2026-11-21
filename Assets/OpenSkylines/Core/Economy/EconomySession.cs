using System;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// The economy of the running game, and what it is built from: the goods
    /// catalogue and fiscal rules (loaded with the game's packages and
    /// ruleset) and the services other systems plug in. The simulation starts
    /// the <see cref="EconomyWorld"/> on the first tick once both are known.
    ///
    /// Other systems connect by replacing a service, for example
    /// <c>EconomySession.Services.Households = new PeopleDirectory(...)</c>,
    /// before the game starts or at any time between ticks.
    /// </summary>
    public static class EconomySession
    {
        public static GoodsCatalog Catalog { get; private set; }
        public static IFiscalRules Rules { get; private set; }
        public static EconomyServices Services { get; private set; } = new EconomyServices();

        /// <summary>The running economy, or null before the game's first tick.</summary>
        public static EconomyWorld Current { get; private set; }

        /// <summary>Raised when a game's economy starts.</summary>
        public static event Action<EconomyWorld> Started;

        /// <summary>Sets the content and rules for the next game (called when its packages and ruleset load).</summary>
        public static void Prepare(GoodsCatalog catalog, IFiscalRules rules)
        {
            Catalog = catalog;
            Rules = rules;
            Current = null;
        }

        public static bool CanStart => Catalog != null && Rules != null;

        public static EconomyWorld Start(uint seed, long calendarMs, bool unlimitedMoney)
        {
            if (!CanStart)
            {
                throw new InvalidOperationException("the economy needs a goods catalogue and fiscal rules first");
            }

            Current = new EconomyWorld(Catalog, Rules, Services, seed, calendarMs);
            Current.Budget.UnlimitedMoney = unlimitedMoney;
            Started?.Invoke(Current);
            return Current;
        }

        /// <summary>Rebuilds the economy of a saved game (the save section calls it after the packages and ruleset loaded).</summary>
        public static EconomyWorld Load(uint seed, System.IO.BinaryReader reader)
        {
            if (!CanStart)
            {
                throw new InvalidOperationException("the economy needs a goods catalogue and fiscal rules before a save can load");
            }

            var world = new EconomyWorld(Catalog, Rules, Services, seed, 0);
            world.Read(reader);
            Current = world;
            Started?.Invoke(world);
            return world;
        }

        /// <summary>Forgets the running economy and the plugged-in services (back to the menu, or a new game).</summary>
        public static void Reset()
        {
            Current = null;
            Services = new EconomyServices();
        }

#if UNITY_5_3_OR_NEWER
        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Reset();
            Catalog = null;
            Rules = null;
            Started = null;
        }
#endif
    }
}
