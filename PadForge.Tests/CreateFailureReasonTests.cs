using System;
using System.Collections.Generic;
using System.Reflection;
using HIDMaestro;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Resources.Strings;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The status line of a HIDMaestro controller that could not be made names
    /// the cause where the user can do something about it: another copy of
    /// PadForge holds the controller's key, or the PC has a driver newer than
    /// this build supports. Both read "could not be created" and nothing more
    /// through 7.0.0. The exceptions are the library's own, made through their
    /// internal constructors.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class CreateFailureReasonTests
    {
        private static ConstructorInfo Constructor(Type type)
            => Assert.Single(type.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic));

        /// <summary>A refused key with the process that holds it, or with
        /// none, as for a USB/IP port or a device in the way.</summary>
        private static HMResourceInUseException Held(int? holder)
        {
            var make = Constructor(typeof(HMResourceInUseException));
            var arguments = new object[make.GetParameters().Length];
            (arguments[0], arguments[1]) = ("held", "identity key 'padforge:slot0:Xbox'");
            var ex = (HMResourceInUseException)make.Invoke(arguments);
            var field = typeof(HMResourceInUseException).GetField($"<{nameof(HMResourceInUseException.OwnerProcessId)}>k__BackingField",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            field.SetValue(ex, holder);
            Assert.Equal(holder, ex.OwnerProcessId);
            return ex;
        }

        private static HMDriverVersionException Driver(HMDriverVersionProblem problem, Version installed)
            => (HMDriverVersionException)Constructor(typeof(HMDriverVersionException))
                .Invoke(new object[] { problem, "driver", installed, new Version(2, 0, 0), new List<string>() });

        private static Version OwnVersion => typeof(HMContext).Assembly.GetName().Version;

        [Fact]
        public void AKeyAnotherProgramHolds_NamesTheOtherCopy()
            => Assert.Equal(Strings.Instance.Status_SlotCreateHeld_Format,
                InputManager.HidMaestroCreateFailedFormat(Held(Environment.ProcessId + 1)));

        /// <summary>A key this process holds itself, and a refusal that names
        /// no holder, say nothing about another copy.</summary>
        [Fact]
        public void ARefusalWithNoOtherProgram_KeepsThePlainLine()
        {
            Assert.Equal(Strings.Instance.Status_SlotCreateFailed_Format, InputManager.HidMaestroCreateFailedFormat(Held(Environment.ProcessId)));
            Assert.Equal(Strings.Instance.Status_SlotCreateFailed_Format, InputManager.HidMaestroCreateFailedFormat(Held(null)));
            Assert.Equal(Strings.Instance.Status_SlotCreateFailed_Format, InputManager.HidMaestroCreateFailedFormat(new InvalidOperationException("no")));
            Assert.Equal(Strings.Instance.Status_SlotCreateFailed_Format, InputManager.HidMaestroCreateFailedFormat(null));
        }

        [Theory]
        [InlineData(HMDriverVersionProblem.ProtocolNotServed)]
        [InlineData(HMDriverVersionProblem.ValueNotRead)]
        public void ADriverNewerThanThisBuilds_AsksForAnUpdate(HMDriverVersionProblem problem)
        {
            var own = OwnVersion;
            foreach (var newer in new[]
            {
                new Version(own.Major, own.Minor, own.Build + 1), new Version(own.Major, own.Minor + 1, 0), new Version(own.Major + 1, 0, 0),
            })
                Assert.Equal(Strings.Instance.Status_SlotCreateDriverNewer_Format, InputManager.HidMaestroCreateFailedFormat(Driver(problem, newer)));
        }

        /// <summary>The next create replaces an older driver, so an update of
        /// PadForge would not help. A driver that wrote no version reads
        /// 0.0.0.</summary>
        [Theory]
        [InlineData(HMDriverVersionProblem.ProtocolNotServed)]
        [InlineData(HMDriverVersionProblem.ValueNotRead)]
        public void ADriverOfThisReleaseOrOlder_KeepsThePlainLine(HMDriverVersionProblem problem)
        {
            var own = OwnVersion;
            foreach (var other in new[]
            {
                new Version(own.Major, own.Minor, own.Build), new Version(own.Major, own.Minor), own, new Version(2, 0, 0), new Version(0, 0, 0),
            })
                Assert.Equal(Strings.Instance.Status_SlotCreateFailed_Format, InputManager.HidMaestroCreateFailedFormat(Driver(problem, other)));
        }

        /// <summary>The way of a real failure: the line names the controller as
        /// the UI does.</summary>
        [Fact]
        public void TheStatusLine_NamesTheControllerAndTheCause()
        {
            using var orders = new SlotOrdersScope();
            var im = new InputManager();
            var raised = new List<string>();
            im.ErrorOccurred += (_, e) => { lock (raised) raised.Add(e.Message); };
            var raise = typeof(InputManager).GetMethod("RaiseCreateError", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(raise);

            raise.Invoke(im, new object[] { 5, VirtualControllerType.Xbox, Held(Environment.ProcessId + 1) });
            raise.Invoke(im, new object[] { 2, VirtualControllerType.Extended, Driver(HMDriverVersionProblem.ProtocolNotServed, new Version(OwnVersion.Major + 1, 0, 0)) });

            var strings = Strings.Instance;
            lock (raised)
                Assert.Equal(new[]
                {
                    string.Format(strings.Status_SlotCreateHeld_Format, string.Format(strings.Main_VirtualController_Format, 6)),
                    string.Format(strings.Status_SlotCreateDriverNewer_Format, string.Format(strings.Main_VirtualController_Format, 3)),
                }, raised);
        }
    }
}
