using System;
using System.Windows.Forms;

namespace WmpDark
{
    /// <summary>
    /// Host for the genuine Windows Media Player ActiveX control (wmp.dll).
    /// No type-library import is used: the control is created by CLSID and driven
    /// through its IDispatch (dual) interface, so the build has no interop
    /// assembly to regenerate and no dependency on the WMP SDK.
    /// </summary>
    internal sealed class AxWmp : AxHost
    {
        /// <summary>CLSID of the Windows Media Player control registered by wmp.dll.</summary>
        public const string WmpControlClsid = "6BF52A52-394A-11D3-B153-00C04F79FAA6";

        public AxWmp() : base(WmpControlClsid)
        {
            Dock = DockStyle.Fill;
        }

        /// <summary>The hosted COM object, used for late-bound calls.</summary>
        public object? OcxObject => GetOcx();
    }
}
