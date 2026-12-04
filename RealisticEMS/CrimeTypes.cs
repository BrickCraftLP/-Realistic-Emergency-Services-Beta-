using Colossal.Entities;
using Colossal.Serialization.Entities;
using Game.Buildings;
using Game.Citizens;
using Game.Companies;
using Game.Economy;
using Unity.Entities;
using Unity.Mathematics;

namespace RealisticEMS
{
    public enum CrimeKind : byte { None, ShopRobbery, Shoplifting, BreakIn, Burglary, Domestic, Assault, Vandalism, Theft, Robbery }

    /// <summary>What a crime scene turned out to be, decided once when the police call comes in (Setting.CrimeTypes).</summary>
    public struct CrimeCall : IComponentData, ISerializable
    {
        public byte m_Kind;
        public void Serialize<TWriter>(TWriter w) where TWriter : IWriter => w.Write(m_Kind);
        public void Deserialize<TReader>(TReader r) where TReader : IReader => r.Read(out m_Kind);
    }

    /// <summary>
    /// Crime types on top of vanilla's single robbery. Vanilla decides where a crime happens (the criminal walks to a building
    /// with high CrimeProducer.m_Crime) and steals money; this decides what it looks like from the building, the hour and chance,
    /// and adds the consequences: a victim who needs an ambulance (AMPDS 04 / 27) or damage the renters pay for.
    /// </summary>
    public static class CrimeTypes
    {
        private struct Row
        {
            public int Live, Report, Min, VictimPct, Damage;
            public bool Violent;
            public string Sde, Sen, Rde, Ren;
        }

        // Indexed by CrimeKind. Live/Report: priority while the offender is there / after they fled. Damage: max money the renters lose.
        private static readonly Row[] Rows =
        {
            default,
            new Row { Live = 1, Report = 3, Min = 50, Violent = true, VictimPct = 25, Sde = "RAUB", Sen = "ROB", Rde = "Raubüberfall Geschäft", Ren = "Shop robbery" },
            new Row { Live = 3, Report = 4, Min = 25, Sde = "LADEN", Sen = "SHOP", Rde = "Ladendiebstahl", Ren = "Shoplifting" },
            new Row { Live = 2, Report = 4, Min = 40, Damage = 800, Sde = "EINBR", Sen = "BURG", Rde = "Einbruch Betrieb", Ren = "Commercial break-in" },
            new Row { Live = 2, Report = 3, Min = 40, Damage = 300, Sde = "EINBR", Sen = "BURG", Rde = "Wohnungseinbruch", Ren = "Residential burglary" },
            new Row { Live = 1, Report = 2, Min = 45, Violent = true, VictimPct = 40, Sde = "HG", Sen = "DV", Rde = "Häusliche Gewalt", Ren = "Domestic violence" },
            new Row { Live = 1, Report = 3, Min = 40, Violent = true, VictimPct = 60, Sde = "KV", Sen = "ASLT", Rde = "Körperverletzung", Ren = "Assault" },
            new Row { Live = 3, Report = 4, Min = 25, Damage = 1000, Sde = "SACHB", Sen = "VAND", Rde = "Sachbeschädigung", Ren = "Vandalism" },
            new Row { Live = 2, Report = 4, Min = 30, Sde = "DIEB", Sen = "THEFT", Rde = "Diebstahl", Ren = "Theft" },
            new Row { Live = 1, Report = 3, Min = 45, Violent = true, VictimPct = 30, Sde = "RAUB", Sen = "ROB", Rde = "Raubüberfall", Ren = "Robbery" },
        };

        private const CrimeKind SR = CrimeKind.ShopRobbery, SL = CrimeKind.Shoplifting, BI = CrimeKind.BreakIn, BU = CrimeKind.Burglary,
            DV = CrimeKind.Domestic, AS = CrimeKind.Assault, VA = CrimeKind.Vandalism, TH = CrimeKind.Theft, RO = CrimeKind.Robbery;

        // [building class][day, night] -> weighted kinds. Classes: commercial, residential, office, industrial, other.
        // ponytail: hand-tuned weights; edit here if a mix feels off.
        private static readonly (CrimeKind k, int w)[][][] Mix =
        {
            new[] { new[] { (SL, 5), (SR, 2), (AS, 1), (VA, 1) }, new[] { (BI, 3), (SR, 2), (AS, 2), (VA, 2) } },
            new[] { new[] { (BU, 5), (DV, 2), (VA, 1) },          new[] { (DV, 4), (BU, 2), (VA, 1), (AS, 1) } },
            new[] { new[] { (TH, 4), (VA, 1), (AS, 1) },          new[] { (BI, 4), (VA, 2) } },
            new[] { new[] { (TH, 3), (VA, 2) },                   new[] { (BI, 4), (VA, 3) } },
            new[] { new[] { (RO, 2), (VA, 2), (AS, 1) },          new[] { (RO, 2), (VA, 2), (AS, 2) } },
        };

        public static bool Night(int hour) => hour >= 22 || hour < 6;

        public static int ClassOf(EntityManager em, Entity site) =>
            em.HasComponent<CommercialProperty>(site) ? 0 : em.HasComponent<ResidentialProperty>(site) ? 1
            : em.HasComponent<OfficeProperty>(site) ? 2 : em.HasComponent<IndustrialProperty>(site) ? 3 : 4;

        public static CrimeKind Pick(int cls, bool night, float roll01)
        {
            var mix = Mix[math.clamp(cls, 0, 4)][night ? 1 : 0];
            int total = 0; foreach (var (_, w) in mix) total += w;
            int r = (int)(math.saturate(roll01) * total);
            foreach (var (k, w) in mix) if ((r -= w) < 0) return k;
            return mix[mix.Length - 1].k;
        }

        public static PoliceCallType Type(CrimeKind kind, bool done)
        {
            var r = Rows[(int)kind];
            return new PoliceCallType
            {
                Prio = done ? r.Report : r.Live, SuffixDe = r.Sde, SuffixEn = r.Sen, ReasonDe = r.Rde, ReasonEn = r.Ren, Report = done,
                ClearMin = done ? math.max(15, r.Min - 20) : r.Min, Violent = r.Violent && !done,
            };
        }

        /// <summary>Consequences once per crime: maybe a hurt victim on site (ambulance via AMPDS), maybe damage the renters pay.</summary>
        public static void Effects(EntityManager em, Entity site, CrimeKind kind, ref Random rnd)
        {
            var r = Rows[(int)kind];
            if (r.VictimPct > 0 && rnd.NextInt(100) < r.VictimPct) HurtVictim(em, site, kind, ref rnd);
            if (r.Damage > 0 && em.TryGetBuffer(site, true, out DynamicBuffer<Renter> renters) && renters.Length > 0)
            {
                var payer = renters[rnd.NextInt(renters.Length)].m_Renter;
                int amount = rnd.NextInt(r.Damage / 4, r.Damage + 1);
                if (em.TryGetBuffer(payer, false, out DynamicBuffer<Resources> res)) { EconomyUtils.AddResources(Resource.Money, -amount, res); Log.Debug($"crime site={site.Index} {kind}: damage {amount} paid by {payer.Index}"); }
            }
        }

        /// <summary>Someone who is in the building right now (resident or employee) gets hurt; AMPDS 04 assault, robbery sometimes 27 weapon.</summary>
        private static void HurtVictim(EntityManager em, Entity site, CrimeKind kind, ref Random rnd)
        {
            var victim = Entity.Null; int seen = 0;
            if (!em.TryGetBuffer(site, true, out DynamicBuffer<Renter> renters)) return;
            var pick = rnd; // local functions cannot use the ref parameter
            void Consider(Entity c)
            {
                if (!em.TryGetComponent(c, out CurrentBuilding cb) || cb.m_CurrentBuilding != site || em.HasComponent<HealthProblem>(c) || Ampds.Forced.ContainsKey(c)) return;
                if (pick.NextInt(++seen) == 0) victim = c; // reservoir pick: uniform without a list
            }
            for (int i = 0; i < renters.Length; i++)
            {
                var renter = renters[i].m_Renter;
                if (em.TryGetBuffer(renter, true, out DynamicBuffer<HouseholdCitizen> hh)) for (int j = 0; j < hh.Length; j++) Consider(hh[j].m_Citizen);
                if (em.TryGetBuffer(renter, true, out DynamicBuffer<Employee> emp)) for (int j = 0; j < emp.Length; j++) Consider(emp[j].m_Worker);
            }
            rnd = pick;
            if (victim == Entity.Null) return; // nobody there: no victim
            bool weapon = (kind == CrimeKind.ShopRobbery || kind == CrimeKind.Robbery) && rnd.NextInt(5) == 0;
            int health = em.TryGetComponent(victim, out Citizen cz) ? cz.m_Health : 80;
            var code = Ampds.PickIn(weapon ? 27 : 4, health, victim.Index * 31 + victim.Version);
            if (code == null) return;
            Ampds.Forced[victim] = code;
            var e = em.CreateEntity(ComponentType.ReadWrite<Game.Common.Event>(), ComponentType.ReadWrite<Game.Events.AddHealthProblem>());
            em.SetComponentData(e, new Game.Events.AddHealthProblem { m_Event = Entity.Null, m_Target = victim, m_Flags = HealthProblemFlags.Injured | HealthProblemFlags.RequireTransport });
            Log.Info($"crime site={site.Index} {kind}: victim={victim.Index} hurt, ambulance call {code}");
        }

        internal static void SelfCheck()
        {
            void Expect(bool ok, string what) { if (!ok) Log.Error("CrimeTypes self-check failed: " + what); }
            Expect(Rows.Length == (int)CrimeKind.Robbery + 1, "one row per kind");
            for (int c = 0; c < 5; c++)
                for (int n = 0; n < 2; n++)
                {
                    Expect(Pick(c, n == 1, 0f) == Mix[c][n][0].k, $"low roll -> first kind c={c}");
                    Expect(Pick(c, n == 1, 1f) == Mix[c][n][Mix[c][n].Length - 1].k, $"top roll -> last kind c={c}");
                }
            Expect(Pick(0, false, 0.1f) == CrimeKind.Shoplifting && Pick(1, true, 0.1f) == CrimeKind.Domestic, "day shop / night home");
            Expect(Night(23) && Night(3) && !Night(6) && !Night(14), "night hours");
            var t = Type(CrimeKind.Assault, true);
            Expect(t.Prio == 3 && !t.Violent && t.Report && t.ClearMin == 20, "fled assault -> P3 report");
        }
    }
}
