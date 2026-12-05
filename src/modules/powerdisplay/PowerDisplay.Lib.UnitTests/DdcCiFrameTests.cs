// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PowerDisplay.Common.Drivers.DDC;

namespace PowerDisplay.UnitTests;

[TestClass]
public class DdcCiFrameTests
{
    [TestMethod]
    public void GetVcp_Brightness_MatchesSpecExample()
    {
        CollectionAssert.AreEqual(new byte[] { 0x82, 0x01, 0x10, 0xAC }, DdcCiFrame.GetVcp(0x10));
    }

    [TestMethod]
    public void SetVcp_EncodesValueBigEndianWithChecksum()
    {
        CollectionAssert.AreEqual(new byte[] { 0x84, 0x03, 0x10, 0x00, 0x0F, 0xA7 }, DdcCiFrame.SetVcp(0x10, 15));
    }

    [TestMethod]
    public void GetCapabilities_EncodesOffset()
    {
        var frame = DdcCiFrame.GetCapabilities(0x0120);

        CollectionAssert.AreEqual(new byte[] { 0x83, 0xF3, 0x01, 0x20 }, frame[..4]);
        Assert.AreEqual(Checksum(0x6E ^ 0x51, frame[..4]), frame[4]);
    }

    [TestMethod]
    public void DecodeVcpReply_RealMonitorReply_ReturnsCurrentAndMaximum()
    {
        byte[] reply = [0x6E, 0x88, 0x02, 0x00, 0x10, 0x00, 0x00, 0x32, 0x00, 0x17, 0x81, 0x28];

        var status = DdcCiFrame.DecodeVcpReply(reply, 0x10, out var current, out var maximum);

        Assert.AreEqual(DdcCiFrame.VcpReplyStatus.Ok, status);
        Assert.AreEqual(23u, current);
        Assert.AreEqual(50u, maximum);
    }

    [TestMethod]
    public void DecodeVcpReply_UnsupportedResultCode_ReturnsUnsupported()
    {
        var reply = Reply([0x02, 0x01, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00]);

        Assert.AreEqual(DdcCiFrame.VcpReplyStatus.Unsupported, DdcCiFrame.DecodeVcpReply(reply, 0x10, out _, out _));
    }

    [TestMethod]
    public void DecodeVcpReply_ReplyForOtherCode_ReturnsInvalid()
    {
        var reply = Reply([0x02, 0x00, 0x12, 0x00, 0x00, 0x64, 0x00, 0x32]);

        Assert.AreEqual(DdcCiFrame.VcpReplyStatus.Invalid, DdcCiFrame.DecodeVcpReply(reply, 0x10, out _, out _));
    }

    [TestMethod]
    public void DecodeVcpReply_BadChecksum_ReturnsInvalid()
    {
        byte[] reply = [0x6E, 0x88, 0x02, 0x00, 0x10, 0x00, 0x00, 0x32, 0x00, 0x17, 0x80];

        Assert.AreEqual(DdcCiFrame.VcpReplyStatus.Invalid, DdcCiFrame.DecodeVcpReply(reply, 0x10, out _, out _));
    }

    [TestMethod]
    public void DecodeVcpReply_NullMessageOrEmptyBuffer_ReturnsInvalid()
    {
        Assert.AreEqual(DdcCiFrame.VcpReplyStatus.Invalid, DdcCiFrame.DecodeVcpReply(Reply([]), 0x10, out _, out _));
        Assert.AreEqual(DdcCiFrame.VcpReplyStatus.Invalid, DdcCiFrame.DecodeVcpReply(new byte[12], 0x10, out _, out _));
    }

    [TestMethod]
    public void DecodeCapabilitiesReply_ReturnsFragmentText()
    {
        var reply = Reply([0xE3, 0x00, 0x20, .. Encoding.ASCII.GetBytes("(prot")]);

        var fragment = DdcCiFrame.DecodeCapabilitiesReply(reply, 0x20);

        Assert.AreEqual("(prot", Encoding.ASCII.GetString(fragment!));
    }

    [TestMethod]
    public void DecodeCapabilitiesReply_EndOfString_ReturnsEmpty()
    {
        var fragment = DdcCiFrame.DecodeCapabilitiesReply(Reply([0xE3, 0x01, 0x40]), 0x140);

        Assert.IsNotNull(fragment);
        Assert.AreEqual(0, fragment.Length);
    }

    [TestMethod]
    public void DecodeCapabilitiesReply_WrongOffset_ReturnsNull()
    {
        Assert.IsNull(DdcCiFrame.DecodeCapabilitiesReply(Reply([0xE3, 0x00, 0x00, (byte)'(']), 0x20));
    }

    [TestMethod]
    public void DecodeCapabilitiesReply_TruncatedBuffer_ReturnsNull()
    {
        var reply = Reply([0xE3, 0x00, 0x00, .. Encoding.ASCII.GetBytes("(prot")]);

        Assert.IsNull(DdcCiFrame.DecodeCapabilitiesReply(reply.AsSpan(0, 6), 0));
    }

    private static byte[] Reply(byte[] payload)
    {
        byte[] header = [0x6E, (byte)(0x80 | payload.Length)];
        byte[] body = [.. header, .. payload];
        return [.. body, Checksum(0x50, body)];
    }

    private static byte Checksum(byte seed, byte[] bytes) =>
        bytes.Aggregate(seed, (acc, b) => (byte)(acc ^ b));
}
