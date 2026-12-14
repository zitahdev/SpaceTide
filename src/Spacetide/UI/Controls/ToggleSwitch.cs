using System.Windows.Automation.Peers;
using System.Windows.Controls.Primitives;

namespace Spacetide.UI.Controls
{
    /// <summary>An on/off setting that takes effect as soon as it changes.</summary>
    public sealed class ToggleSwitch : ToggleButton
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        sealed class Peer : ToggleButtonAutomationPeer
        {
            public Peer(ToggleSwitch owner) : base(owner) { }
            protected override string GetClassNameCore() => nameof(ToggleSwitch);
            protected override string GetLocalizedControlTypeCore() => "switch";
        }
    }
}
