using System;
using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PadForge.Engine.Common;
using PadForge.Resources.Strings;
using PadForge.Services.Automation;
using PadForge.Services.RemotePlay;

namespace PadForge.ViewModels
{
    /// <summary>
    /// A question put to the user: a program's call (#600), or a device that
    /// asks to watch this PC (Remote Play). The Automation page or the Remote
    /// Play page lists it under Waiting for You, and the request card shows it
    /// above other windows. Both show the same item, and an answer from either
    /// ends the question for both.
    /// </summary>
    public sealed class RequestItem : ObservableObject
    {
        /// <summary>How many detail lines the request card shows. The rest
        /// are counted under them. The page shows every line.</summary>
        internal const int CardDetailLines = 6;

        private readonly string _ids;
        private bool _remember, _control, _proposed;

        /// <summary>A program's question. The answer ends it in
        /// AutomationApprovals.</summary>
        internal RequestItem(PendingApproval pending, Func<int, bool, bool> answer)
            : this("Automation_", pending.Id, pending.Request.Kind, pending.Expires, ShownText.Clean(pending.Request.Title ?? string.Empty),
                pending.Request.From != null ? ShownText.Clean(pending.Request.From) : FromLine(pending.Request.Who), pending.Request.Detail)
        {
            var request = pending.Request;
            Code = request.Code == null ? null : PadForge.Services.Automation.Web.WebSecrets.Spaced(request.Code);
            CodeLead = request.Code == null ? null : ShownText.Clean(request.CodeLead ?? string.Empty);
            CodeAfter = request.Code == null ? null : ShownText.Clean(request.CodeAfter ?? string.Empty);
            AllowCommand = new RelayCommand(() => answer?.Invoke(Id, true));
            DenyCommand = new RelayCommand(() => answer?.Invoke(Id, false));
        }

        /// <summary>A device's question. The answer goes to
        /// RemotePlaySessions, with whether to keep it for the device and
        /// whether the device may control this PC.</summary>
        internal RequestItem(RemotePlayEntry entry, Func<int, bool, bool, bool, bool> answer)
            : this("RemotePlay_", entry.Id, ApprovalKind.Consent, entry.QuestionEnds, TitleOf(entry), FromOf(entry),
                new[] { Strings.Instance.Extras_RemotePlay_Ask_Detail })
        {
            CanRemember = entry.CanRemember;
            CanControl = true;
            _control = _proposed = entry.Input;
            AllowCommand = new RelayCommand(() => answer?.Invoke(Id, true, Remember, Control));
            DenyCommand = new RelayCommand(() => answer?.Invoke(Id, false, Remember, false));
        }

        private RequestItem(string ids, int id, ApprovalKind kind, DateTimeOffset expires, string title, string from, IEnumerable<string> lines)
        {
            _ids = ids;
            Id = id;
            Kind = kind;
            Expires = expires;
            Title = title;
            From = from;
            var detail = new List<string>();
            if (lines != null)
                foreach (string line in lines)
                    if (!string.IsNullOrWhiteSpace(line)) detail.Add(ShownText.Clean(line));
            Detail = detail;
            CardDetail = detail.Count <= CardDetailLines ? detail : detail.GetRange(0, CardDetailLines);
            int rest = detail.Count - CardDetail.Count;
            CardDetailRest = rest > 0
                ? string.Format(CultureInfo.CurrentCulture, Strings.Instance.Automation_Request_MoreDetail_Format, rest)
                : null;
        }

        private static string TitleOf(RemotePlayEntry entry)
            => string.Format(CultureInfo.CurrentCulture, Strings.Instance.Extras_RemotePlay_Ask_Title_Format, ShownText.Clean(entry.Name ?? string.Empty));

        private static string FromOf(RemotePlayEntry entry)
            => string.Format(CultureInfo.CurrentCulture, entry.Peer != null ? Strings.Instance.Extras_RemotePlay_Ask_FromPc_Format
                : Strings.Instance.Extras_RemotePlay_Ask_FromBrowser_Format, ShownText.Clean(entry.Address ?? string.Empty));

        /// <summary>Whether this is what that device asks now, in the language
        /// in use. A page that asks again under another name puts another
        /// question.</summary>
        internal bool Asks(RemotePlayEntry entry) => Id == entry.Id && Title == TitleOf(entry) && From == FromOf(entry);

        /// <summary>The question's ID in AutomationApprovals or in
        /// RemotePlaySessions.</summary>
        public int Id { get; }

        /// <summary>When the question ends unanswered, which counts as
        /// no.</summary>
        internal DateTimeOffset Expires { get; }

        /// <summary>What is asked, in a few words.</summary>
        public string Title { get; }

        /// <summary>Who asks: the program's image as Windows gives it, by
        /// its full path and its signer, and the name the program gave
        /// itself where it gave one. For a device, the address its browser
        /// came from, or the paired PC.</summary>
        public string From { get; }

        /// <summary>Every line that says what would change.</summary>
        public IReadOnlyList<string> Detail { get; }

        /// <summary>Whether the answer can be kept for who asks: for a device
        /// PadForge will know again.</summary>
        public bool CanRemember { get; }

        /// <summary>The box beside the answers: keep this one, Allow as Always
        /// Allow and Don't Allow as Never Allow.</summary>
        public bool Remember
        {
            get => _remember;
            set => SetProperty(ref _remember, value);
        }

        /// <summary>Whether the answer can also give control of this PC: to a
        /// device that asks to watch it.</summary>
        public bool CanControl { get; }

        /// <summary>The box that gives an allowed device touch, mouse and
        /// keyboard here. It starts as the device had it last.</summary>
        public bool Control
        {
            get => _control;
            set => SetProperty(ref _control, value);
        }

        /// <summary>The user decided about the device while its question waits,
        /// in the Devices list or for another place at the same PC. The box
        /// follows, since the answer holds for the whole device.</summary>
        internal void Propose(bool control)
        {
            if (control != _proposed) Control = _proposed = control;
        }

        /// <summary>A web sign-in's code as the card shows it, two groups of
        /// three digits, or null (#600 item 11). Only the request card binds
        /// it.</summary>
        public string Code { get; }

        /// <summary>The card's line above the code.</summary>
        public string CodeLead { get; }

        /// <summary>The card's line under the code.</summary>
        public string CodeAfter { get; }

        /// <summary>Whether the card shows a code.</summary>
        public bool HasCode => Code != null;

        /// <summary>The first <see cref="CardDetailLines"/> lines, for the
        /// request card.</summary>
        public IReadOnlyList<string> CardDetail { get; }

        /// <summary>How many lines the card leaves out, in words, or null
        /// when it shows them all.</summary>
        public string CardDetailRest { get; }

        /// <summary>What the question is, which words its two answers.</summary>
        internal ApprovalKind Kind { get; }

        /// <summary>The page's two answers in the words the request card
        /// gives them: Not Now and Show for a show, Don't Allow and Allow
        /// for the rest.</summary>
        public string DenyWords => DenyWordsFor(Kind);
        public string AllowWords => AllowWordsFor(Kind);

        internal static string DenyWordsFor(ApprovalKind kind) =>
            kind == ApprovalKind.Show ? Strings.Instance.Automation_Request_NotNow : Strings.Instance.Automation_Request_Deny;

        internal static string AllowWordsFor(ApprovalKind kind) =>
            kind == ApprovalKind.Show ? Strings.Instance.Automation_Request_Show : Strings.Instance.Automation_Request_Allow;

        /// <summary>The ids of the page's two buttons and of its boxes for
        /// this question.</summary>
        public string AllowId => _ids + "Allow_" + Id.ToString(CultureInfo.InvariantCulture);
        public string DenyId => _ids + "Deny_" + Id.ToString(CultureInfo.InvariantCulture);
        public string RememberId => _ids + "Remember_" + Id.ToString(CultureInfo.InvariantCulture);
        public string ControlId => _ids + "AskControl_" + Id.ToString(CultureInfo.InvariantCulture);

        public RelayCommand AllowCommand { get; }
        public RelayCommand DenyCommand { get; }

        /// <summary>The line that says who asks. A name the program gave
        /// itself is its own claim, so it is shown as one, beside the image
        /// Windows gives. A name PadForge took from the image is no claim,
        /// and the image alone says it. The image is its full path, since a
        /// program can copy itself to any file name, and its signer when
        /// Windows trusts its signature.</summary>
        internal static string FromLine(AutomationProgram who)
        {
            var s = Strings.Instance;
            string image = ImageLine(who);
            string name = ShownText.Clean(who?.Name);
            if (string.IsNullOrEmpty(image))
                return string.IsNullOrEmpty(name)
                    ? s.Automation_Request_FromUnknown
                    : string.Format(CultureInfo.CurrentCulture, s.Automation_Request_FromClaimedOnly_Format, name);
            if (IsOwnClaim(who))
                return string.Format(CultureInfo.CurrentCulture, s.Automation_Request_FromClaimed_Format, name, image);
            return string.Format(CultureInfo.CurrentCulture, s.Automation_Request_From_Format, image);
        }

        /// <summary>A program's image as the user is shown it: its full
        /// path, or its file name where Windows gave no path, with who
        /// signed it, or that nobody did. Null when Windows named
        /// neither.</summary>
        internal static string ImageLine(AutomationProgram who)
        {
            string image = ShownText.Clean(!string.IsNullOrEmpty(who?.ImagePath) ? who.ImagePath : who?.ImageName);
            if (string.IsNullOrEmpty(image)) return null;
            var s = Strings.Instance;
            string signer = ShownText.Clean(who.Signer);
            return string.IsNullOrEmpty(signer)
                ? string.Format(CultureInfo.CurrentCulture, s.Automation_Program_NotSigned_Format, image)
                : string.Format(CultureInfo.CurrentCulture, s.Automation_Program_Signed_Format, image, signer);
        }

        /// <summary>Whether the program's name is its own word: a name other
        /// than the one PadForge makes from the image name.</summary>
        internal static bool IsOwnClaim(AutomationProgram who)
        {
            if (who == null || string.IsNullOrEmpty(who.Name)) return false;
            if (string.IsNullOrEmpty(who.ImageName)) return true;
            // The name PadForge makes from the image, made as the hello
            // makes it (AutomationSession.Hello).
            string made = ProgramDeviceDeclaration.Clean(PadForge.Common.Input.RunningProcessList.ShortName(who.ImageName),
                ProgramDeviceDeclaration.LongestName);
            return !string.Equals(ShownText.Clean(who.Name), made, StringComparison.Ordinal)
                && !string.Equals(who.Name, PadForge.Common.Input.RunningProcessList.ShortName(who.ImageName), StringComparison.Ordinal);
        }

        /// <summary>What a screen reader says for the item in a list.</summary>
        public override string ToString() => Title + ". " + From;
    }
}
