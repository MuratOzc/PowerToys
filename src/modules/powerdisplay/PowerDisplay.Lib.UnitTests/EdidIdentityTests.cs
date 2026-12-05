// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PowerDisplay.Common.Drivers.DDC;

namespace PowerDisplay.UnitTests;

[TestClass]
public class EdidIdentityTests
{
    [TestMethod]
    public void PnpId_DecodesManufacturerAndProductCode()
    {
        Assert.AreEqual("SAM73D0", EdidIdentity.PnpId(Edid(productCode: 0x73D0)));
    }

    [TestMethod]
    public void ModelName_ReadsMonitorNameDescriptor()
    {
        Assert.AreEqual("Odyssey G95NC", EdidIdentity.ModelName(Edid(productCode: 0x73D0)));
    }

    [TestMethod]
    public void ModelName_ShortNameTerminatedByNewline_IsTrimmed()
    {
        Assert.AreEqual("U2720Q", EdidIdentity.ModelName(Edid(productCode: 0x1234, name: "U2720Q\n      ")));
    }

    [TestMethod]
    public void PanelKey_SameMonitorOnTwoInputs_IsEqual()
    {
        Assert.AreEqual(
            EdidIdentity.PanelKey(Edid(productCode: 0x73D0)),
            EdidIdentity.PanelKey(Edid(productCode: 0x7474)));
    }

    [TestMethod]
    public void PanelKey_DifferentSerial_Differs()
    {
        Assert.AreNotEqual(
            EdidIdentity.PanelKey(Edid(productCode: 0x73D0, serial: 1)),
            EdidIdentity.PanelKey(Edid(productCode: 0x73D0, serial: 2)));
    }

    [TestMethod]
    public void ShortEdid_ReturnsEmpty()
    {
        var edid = new byte[64];

        Assert.AreEqual(string.Empty, EdidIdentity.PnpId(edid));
        Assert.AreEqual(string.Empty, EdidIdentity.PanelKey(edid));
        Assert.AreEqual(string.Empty, EdidIdentity.ModelName(edid));
    }

    private static byte[] Edid(ushort productCode, uint serial = 0x30525047, string name = "Odyssey G95NC")
    {
        var edid = new byte[128];
        byte[] header = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];
        header.CopyTo(edid, 0);

        const int manufacturer = (('S' - 'A' + 1) << 10) | (('A' - 'A' + 1) << 5) | ('M' - 'A' + 1);
        edid[8] = manufacturer >> 8;
        edid[9] = manufacturer & 0xFF;
        edid[10] = (byte)productCode;
        edid[11] = (byte)(productCode >> 8);
        System.BitConverter.GetBytes(serial).CopyTo(edid, 12);

        edid[72 + 3] = 0xFC;
        Encoding.ASCII.GetBytes(name.PadRight(13)[..13]).CopyTo(edid, 72 + 5);
        return edid;
    }
}
