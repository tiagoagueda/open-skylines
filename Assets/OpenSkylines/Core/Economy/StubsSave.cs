using System;
using System.Collections.Generic;
using System.IO;

namespace OpenSkylines.Core.Economy
{
    // Saving the stand-ins, so a game played with them (the demo, a city
    // before the real systems exist) loads and plays on exactly the same.

    public sealed partial class SyntheticHouseholds : IEconomySaveable
    {
        public void Write(BinaryWriter w)
        {
            w.Write(BenefitCents);
            w.Write(m_Households.Count);
            foreach (Household h in m_Households)
            {
                w.Write(h.Id);
                EconomyWorld.WritePoint(w, h.Home);
                w.Write(h.Cash);
                w.Write(h.IncomeThisMonth);
                w.Write(h.IncomeLastMonth);
                w.Write(h.HomeValue);
                w.Write(h.Dependants);
                w.Write(h.Workers.Count);
                foreach (Person p in h.Workers)
                {
                    w.Write(p.Id);
                    w.Write((byte)p.Skill);
                    w.Write(p.Works);
                    w.Write(p.FirmId);
                    w.Write(p.Wage);
                }
            }
        }

        public void Read(BinaryReader r)
        {
            BenefitCents = r.ReadInt64();
            m_Households.Clear();
            m_People.Clear();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var h = new Household
                {
                    Id = r.ReadInt32(),
                    Home = EconomyWorld.ReadPoint(r),
                    Cash = r.ReadInt64(),
                    IncomeThisMonth = r.ReadInt64(),
                    IncomeLastMonth = r.ReadInt64(),
                    HomeValue = r.ReadInt64(),
                    Dependants = r.ReadInt32(),
                };
                int workers = r.ReadInt32();
                for (int k = 0; k < workers; k++)
                {
                    var p = new Person { Id = r.ReadInt64(), Skill = (SkillLevel)r.ReadByte(), Works = r.ReadBoolean(), FirmId = r.ReadInt32(), Wage = r.ReadInt64() };
                    h.Workers.Add(p);
                    m_People.Add(p.Id, p);
                }

                m_Households.Add(h);
            }
        }
    }

    public sealed partial class VirtualSites : IEconomySaveable
    {
        public void Write(BinaryWriter w)
        {
            var resources = new List<string>(Resources);
            resources.Sort(StringComparer.Ordinal);
            w.Write(resources.Count);
            foreach (string res in resources) w.Write(res);
            w.Write(m_Sites.Count);
            for (int i = 0; i < m_Sites.Count; i++)
            {
                FirmSite s = m_Sites[i];
                w.Write(s.Id);
                EconomyWorld.WritePoint(w, s.Position);
                w.Write(s.FloorAreaM2);
                w.Write(s.LandUse ?? string.Empty);
                w.Write(s.MaxPollutionClass);
                w.Write(s.MonthlyRentCents);
                w.Write(s.AssessedValueCents);
                w.Write(m_Occupant[i]);
            }
        }

        public void Read(BinaryReader r)
        {
            Resources.Clear();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) Resources.Add(r.ReadString());
            m_Sites.Clear();
            m_Occupant.Clear();
            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                m_Sites.Add(new FirmSite
                {
                    Id = r.ReadInt32(),
                    Position = EconomyWorld.ReadPoint(r),
                    FloorAreaM2 = r.ReadInt32(),
                    LandUse = r.ReadString(),
                    MaxPollutionClass = r.ReadInt32(),
                    MonthlyRentCents = r.ReadInt64(),
                    AssessedValueCents = r.ReadInt64(),
                });
                m_Occupant.Add(r.ReadInt32());
            }
        }
    }

    public sealed partial class DirectFreight : IEconomySaveable
    {
        public void Write(BinaryWriter w)
        {
            w.Write(m_OnTheWay.Count);
            foreach (KeyValuePair<(long arrive, long id), Shipment> kv in m_OnTheWay)
            {
                w.Write(kv.Key.arrive);
                EconomyWorld.WriteShipment(w, kv.Value);
            }
        }

        public void Read(BinaryReader r)
        {
            m_OnTheWay.Clear();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                long arrive = r.ReadInt64();
                Shipment s = EconomyWorld.ReadShipment(r);
                m_OnTheWay.Add((arrive, s.Id), s);
            }
        }
    }

    public sealed partial class FixedConnections : IEconomySaveable
    {
        public void Write(BinaryWriter w)
        {
            w.Write(Version);
            w.Write(m_Links.Count);
            foreach (ExternalLinkView v in m_Links) EconomyWorld.WriteLink(w, v);
        }

        public void Read(BinaryReader r)
        {
            Version = r.ReadInt32();
            m_Links.Clear();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++) m_Links.Add(EconomyWorld.ReadLink(r));
        }
    }
}
