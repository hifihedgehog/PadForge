using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Common.Input;
using PadForge.Engine;

namespace PadForge.Tests
{
    /// <summary>
    /// The seven groups' orders of controllers, empty from here to Dispose and
    /// then as they were. Loading a settings file rebuilds the lists in place,
    /// so a test that loads one and puts back only the created slots leaves
    /// its controller in its group for the next class.
    /// </summary>
    internal sealed class SavedSlotOrders : IDisposable
    {
        private readonly Dictionary<VirtualControllerType, int[]> _orders;

        public SavedSlotOrders()
        {
            _orders = Enum.GetValues<VirtualControllerType>()
                .ToDictionary(type => type, type => SettingsManager.SlotOrders.GetOrderSnapshotFor(type));
            Put(_ => Array.Empty<int>());
        }

        public void Dispose() => Put(type => _orders[type]);

        private void Put(Func<VirtualControllerType, int[]> order)
        {
            foreach (var type in _orders.Keys)
            {
                var list = SettingsManager.SlotOrders.GetOrderFor(type);
                list.Clear();
                list.AddRange(order(type));
            }
        }
    }
}
