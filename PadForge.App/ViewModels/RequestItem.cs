using System;
using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using PadForge.Engine.Common;
using PadForge.Resources.Strings;
using PadForge.Services.Automation;

namespace PadForge.ViewModels
{
    /// <summary>
    /// A question a program's call put to the user (#600), as the Automation
    /// page's Waiting for You card and the request card above other windows
    /// show it. Both show the same item, and an answer from either ends the
    /// question for both (AutomationApprovals.Answer).
    /// </summary>
    public sealed class RequestItem
    {
        /// <summary>How many detail lines the request card shows. The rest
        /// are counted under them. The page shows every line.</summary>
        internal const int CardDetailLines = 6;

        private readonly Func<int, bool, bool> _answer;

        internal RequestItem(PendingApproval pending, Func<int, bool, bool> answer)
        {
            _answer = answer;
            Id = pending.Id;
            Expires = pending.Expires;
            var request = pending.Request;
            Kind = request.Kind;
            Title = ShownText.Clean(request.Title ?? string.Empty);
            From = request.From != null ? ShownText.Clean(request.From) : FromLine(request.Who);
            Code = request.Code == null ? null : PadForge.Services.Automation.Web.WebSecrets.Spaced(request.Code);
            CodeLead = request.Code == null ? null : ShownText.Clean(request.CodeLead ?? string.Empty);
            CodeAfter = request.Code == null ? null : ShownText.Clean(request.CodeAfter ?? string.Empty);
            var detail = new List<string>();
            if (request.Detail != null)
                foreach (string line in request.Detail)
                    if (!string.IsNullOrWhiteSpace(line)) detail.Add(ShownText.Clean(line));
            Detail = detail;
            CardDetail = detail.Count <= CardDetailLines ? detail : detail.GetRange(0, CardDetailLines);
            int rest = detail.Count - CardDetail.Count;
            CardDetailRest = rest > 0
                ? string.Format(CultureInfo.CurrentCulture, Strings.Instance.Automation_Request_MoreDetail_Format, rest)
                : null;
            AllowCommand = new RelayCommand(() => _answer?.Invoke(Id, true));
            DenyCommand = new RelayCommand(() => _answer?.Invoke(Id, false));
        }

        /// <summary>The question's ID in AutomationApprovals.</summary>
        public int Id { get; }

        /// <summary>When the question ends unanswered, which counts as
        /// no.</summary>
        internal DateTimeOffset Expires { get; }

        /// <summary>The change in a few words.</summary>
        public string Title { get; }

        /// <summary>Who asks: the program's image as Windows gives it, by
        /// its full path and its signer, and the name the program gave
        /// itself where it gave one.</summary>
        public string From { get; }

        /// <summary>Every line that says what would change.</summary>
        public IReadOnlyList<string> Detail { get; }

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

        /// <summary>The ids of the page's two buttons for this question.</summary>
        public string AllowId => "Automation_Allow_" + Id.ToString(CultureInfo.InvariantCulture);
        public string DenyId => "Automation_Deny_" + Id.ToString(CultureInfo.InvariantCulture);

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
