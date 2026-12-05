// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;

namespace PowerDisplay.Common.Drivers.DDC
{
    internal static class DdcCiFrame
    {
        internal const byte HostAddress = 0x51;
        internal const byte DisplayAddress = 0x6E;

        private const byte ReplyChecksumSeed = 0x50;
        private const byte GetVcpRequest = 0x01;
        private const byte GetVcpReply = 0x02;
        private const byte SetVcpRequest = 0x03;
        private const byte CapabilitiesRequest = 0xF3;
        private const byte CapabilitiesReply = 0xE3;

        internal enum VcpReplyStatus
        {
            Ok,
            Unsupported,
            Invalid,
        }

        internal static byte[] GetVcp(byte code) => Encode([GetVcpRequest, code]);

        internal static byte[] SetVcp(byte code, uint value) =>
            Encode([SetVcpRequest, code, (byte)(value >> 8), (byte)value]);

        internal static byte[] GetCapabilities(int offset) =>
            Encode([CapabilitiesRequest, (byte)(offset >> 8), (byte)offset]);

        // The host address byte is not included: transports send it as the I2C register byte.
        internal static byte[] Encode(ReadOnlySpan<byte> message)
        {
            var frame = new byte[message.Length + 2];
            frame[0] = (byte)(0x80 | message.Length);
            message.CopyTo(frame.AsSpan(1));

            byte checksum = DisplayAddress ^ HostAddress;
            for (int i = 0; i < frame.Length - 1; i++)
            {
                checksum ^= frame[i];
            }

            frame[^1] = checksum;
            return frame;
        }

        internal static VcpReplyStatus DecodeVcpReply(ReadOnlySpan<byte> reply, byte code, out uint current, out uint maximum)
        {
            current = 0;
            maximum = 0;
            if (!TryGetPayload(reply, out var payload) || payload.Length != 8 ||
                payload[0] != GetVcpReply || payload[2] != code)
            {
                return VcpReplyStatus.Invalid;
            }

            if (payload[1] != 0)
            {
                return VcpReplyStatus.Unsupported;
            }

            maximum = (uint)((payload[4] << 8) | payload[5]);
            current = (uint)((payload[6] << 8) | payload[7]);
            return VcpReplyStatus.Ok;
        }

        // Empty result marks the end of the capabilities string; null means retry the fragment.
        internal static byte[]? DecodeCapabilitiesReply(ReadOnlySpan<byte> reply, int offset)
        {
            if (!TryGetPayload(reply, out var payload) || payload.Length < 3 ||
                payload[0] != CapabilitiesReply || ((payload[1] << 8) | payload[2]) != offset)
            {
                return null;
            }

            return payload[3..].ToArray();
        }

        private static bool TryGetPayload(ReadOnlySpan<byte> reply, out ReadOnlySpan<byte> payload)
        {
            payload = default;
            if (reply.Length < 3 || reply[0] != DisplayAddress || (reply[1] & 0x80) == 0)
            {
                return false;
            }

            int length = reply[1] & 0x7F;
            if (length + 3 > reply.Length)
            {
                return false;
            }

            byte checksum = ReplyChecksumSeed;
            for (int i = 0; i < length + 2; i++)
            {
                checksum ^= reply[i];
            }

            if (checksum != reply[length + 2])
            {
                return false;
            }

            payload = reply.Slice(2, length);
            return true;
        }
    }
}
