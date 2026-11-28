using System.Collections.Generic;

namespace OpenSkylines.Core.Economy
{
    /// <summary>
    /// Read-only lookups for the panels (the firm inspect panel, issue #91):
    /// a firm by id, and the shipments on their way to or from it. Nothing
    /// here changes the economy.
    /// </summary>
    public sealed partial class EconomyWorld
    {
        /// <summary>The firm with an id (open or closed), or null. Ids are the order firms were founded in.</summary>
        public Firm FirmById(int firmId)
        {
            if (firmId >= 0 && firmId < m_Firms.Count && m_Firms[firmId].Id == firmId) return m_Firms[firmId];
            foreach (Firm f in m_Firms)
            {
                if (f.Id == firmId) return f;
            }

            return null;
        }

        /// <summary>
        /// Adds the shipments still on their way to the firm (its suppliers'
        /// deliveries) to <paramref name="inbound"/> and those it sent out (to
        /// its customers) to <paramref name="outbound"/>, each in shipment id
        /// order. Either list may be null.
        /// </summary>
        public void ShipmentsOf(int firmId, List<Shipment> inbound, List<Shipment> outbound)
        {
            int inStart = inbound?.Count ?? 0, outStart = outbound?.Count ?? 0;
            foreach (Shipment s in m_InTransit.Values)
            {
                if (s.ToFirm == firmId) inbound?.Add(s);
                if (s.FromFirm == firmId) outbound?.Add(s);
            }

            inbound?.Sort(inStart, inbound.Count - inStart, ShipmentOrder.Instance);
            outbound?.Sort(outStart, outbound.Count - outStart, ShipmentOrder.Instance);
        }

        sealed class ShipmentOrder : IComparer<Shipment>
        {
            public static readonly ShipmentOrder Instance = new ShipmentOrder();
            public int Compare(Shipment a, Shipment b) => a.Id.CompareTo(b.Id);
        }
    }
}
