namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// Whose budget <see cref="EconomyWorld.Budget"/> is while a command
    /// applies (issue #442): null for the governed municipality's (always, in
    /// single player and one-municipality games), or a neighbour's own budget
    /// while one of its players' commands applies, so what they build is paid
    /// from it. Set only by <c>GovernanceSession.EnterMunicipality</c>, on the
    /// main thread, around one command.
    /// </summary>
    public static class BudgetScope
    {
        public static MunicipalBudget Override { get; internal set; }
    }
}
