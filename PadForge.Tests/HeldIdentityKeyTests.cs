using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The identity key a new controller asks HIDMaestro for while
    /// others run. A controller that stays up keeps the key of the position
    /// it was made at, also when the slots above it move, are deleted or
    /// change their type. HIDMaestro refuses a create whose key a controller
    /// of this process still holds (ControllerLease.ClaimIdentity), and the
    /// slot then has no controller. It takes the first position's key that is
    /// free.</summary>
    [Collection("SettingsManagerStatics")]
    public sealed class HeldIdentityKeyTests : IDisposable
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const VirtualControllerType Xbox = VirtualControllerType.Xbox;
        private const string Profile = "held-key-probe";
        private const int A = 3, B = 4, C = 5;

        private static readonly FieldInfo Context =
            typeof(InputManager).GetField("_hmaestroContext", BindingFlags.Static | BindingFlags.NonPublic)!;

        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly SavedSlotOrders _orders = new();
        private readonly object _context = Context.GetValue(null);
        private readonly InputManager _im = new();

        public HeldIdentityKeyTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            // HIDMaestro's catalog with one profile. It makes no device.
            var context = (HMContext)RuntimeHelpers.GetUninitializedObject(typeof(HMContext));
            typeof(HMContext).GetField("_lock", Private)!.SetValue(context, new object());
            typeof(HMContext).GetField("_profilesById", Private)!.SetValue(context, new Dictionary<string, HMProfile>
            {
                [Profile] = new HMProfileBuilder().Id(Profile).Vid(0xCAFE).Pid(1).Build(),
            });
            Context.SetValue(null, context);
            foreach (int pad in new[] { A, B, C })
            {
                _im.SlotControllerTypes[pad] = Xbox;
                _im.SlotProfileIds[pad] = Profile;
                SettingsManager.SlotOrders.Add(pad, Xbox);
            }
        }

        public void Dispose()
        {
            Context.SetValue(null, _context);
            _orders.Dispose();
            SettingsManager.UserSettings = _settings;
        }

        private IVirtualController[] Slots =>
            (IVirtualController[])typeof(InputManager).GetField("_virtualControllers", Private)!.GetValue(_im)!;

        /// <summary>Builds the slot's controller the way the engine does, up
        /// to the call that would make the device, and gives back the key it
        /// asks for.</summary>
        private string Start(int pad)
        {
            object build = Activator.CreateInstance(
                typeof(InputManager).GetNestedType("ExtendedBuild", BindingFlags.NonPublic)!);
            var made = (HMaestroVirtualController)typeof(InputManager).GetMethod("CreateHMaestroController", Private)!
                .Invoke(_im, new[] { Xbox, Profile, pad, build })!;
            Slots[pad] = made;
            return made.IdentityKey;
        }

        /// <summary>With nothing moved, every slot asks for the key of its
        /// position, so a game finds the controller at the path it stored.</summary>
        [Fact]
        public void ASlot_AsksForItsPositionsKey()
        {
            Assert.Equal("padforge:slot1:Xbox", Start(B));
            Assert.Equal("padforge:slot0:Xbox", Start(A));
            Assert.Equal("padforge:slot2:Xbox", Start(C));
        }

        /// <summary>The upper slot's controller is off, the lower one runs,
        /// and the user drags the lower one above it. The running one is left
        /// alone. The other then comes back.</summary>
        [Fact]
        public void AfterTheRunningOneWasMovedUp_TheOtherStillStarts()
        {
            Assert.Equal("padforge:slot1:Xbox", Start(B));
            var controller = Slots[B];
            SettingsManager.SlotOrders.SwapWithinGroup(A, B, Xbox);
            _im.RerouteVirtualControllersForReorder(Xbox, new[] { A, B, C }, new[] { B, A, C });
            Assert.Same(controller, Slots[B]);

            Assert.Equal("padforge:slot0:Xbox", Start(A));
            Assert.Equal("padforge:slot2:Xbox", Start(C));

            // The one that ran is made anew, for another profile.
            Assert.Equal("padforge:slot1:Xbox", Start(B));
        }

        /// <summary>The user deletes a slot whose controller is off. The one
        /// below it runs on, and the next one starts.</summary>
        [Fact]
        public void AfterAnIdleSlotWasDeleted_TheNextStillStarts()
        {
            Assert.Equal("padforge:slot1:Xbox", Start(B));
            SettingsManager.SlotOrders.Remove(A, Xbox);

            Assert.Equal("padforge:slot0:Xbox", Start(C));
        }

        /// <summary>The slot above goes to another family.</summary>
        [Fact]
        public void AfterASlotChangedItsType_TheNextStillStarts()
        {
            Assert.Equal("padforge:slot1:Xbox", Start(B));
            SettingsManager.SlotOrders.MoveToGroupTail(A, Xbox, VirtualControllerType.PlayStation);

            Assert.Equal("padforge:slot0:Xbox", Start(C));
        }
    }
}
