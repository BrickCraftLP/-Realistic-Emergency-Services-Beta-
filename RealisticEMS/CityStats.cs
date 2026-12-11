using Colossal.UI.Binding;
using Game.City;
using Colossal.Entities;
using Game.Simulation;

namespace RealisticEMS
{
    /// <summary>City numbers for the home rail clock ("stat below" and "Day", home.tsx): sent with the panel push while it is open.</summary>
    public partial class DispatchUISystem
    {
        private RawValueBinding m_CityStats;

        private void CreateCityStats() => AddBinding(m_CityStats = new RawValueBinding(Group, "cityStats", WriteCityStats));

        private void WriteCityStats(IJsonWriter w)
        {
            var em = EntityManager; var city = (m_CitySys ??= World.GetOrCreateSystemManaged<CitySystem>()).City;
            em.TryGetComponent<Population>(city, out var pop);
            bool hasMoney = em.TryGetComponent<PlayerMoney>(city, out var money);
            w.TypeBegin("realisticEMS.CityStats");
            w.PropertyName("speed"); w.Write(m_Sim.selectedSpeed);
            w.PropertyName("pop"); w.Write(pop.m_Population);
            w.PropertyName("happy"); w.Write(pop.m_AverageHappiness);
            w.PropertyName("money"); w.Write(hasMoney ? money.money : 0);
            w.PropertyName("unlimited"); w.Write(hasMoney && money.m_Unlimited);
            w.PropertyName("day"); w.Write((int)(m_Sim.frameIndex / TimeSystem.kTicksPerDay) + 1); // days since the city was founded
            w.TypeEnd();
        }
    }
}
