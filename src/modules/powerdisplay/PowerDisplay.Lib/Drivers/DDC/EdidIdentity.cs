// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Globalization;
using System.Text;

namespace PowerDisplay.Common.Drivers.DDC
{
    internal static class EdidIdentity
    {
        private const int BaseBlockLength = 128;

        // Matches the second segment of a Windows monitor DevicePath, e.g. "SAM7474".
        internal static string PnpId(ReadOnlySpan<byte> edid)
        {
            if (edid.Length < BaseBlockLength)
            {
                return string.Empty;
            }

            int manufacturer = (edid[8] << 8) | edid[9];
            var id = new StringBuilder(7);
            id.Append((char)('A' - 1 + ((manufacturer >> 10) & 0x1F)));
            id.Append((char)('A' - 1 + ((manufacturer >> 5) & 0x1F)));
            id.Append((char)('A' - 1 + (manufacturer & 0x1F)));
            id.Append(((edid[11] << 8) | edid[10]).ToString("X4", CultureInfo.InvariantCulture));
            return id.ToString();
        }

        // Product code is excluded: one monitor reports a different product code on each input.
        internal static string PanelKey(ReadOnlySpan<byte> edid)
        {
            if (edid.Length < BaseBlockLength)
            {
                return string.Empty;
            }

            uint serial = BitConverter.ToUInt32(edid[12..16]);
            return $"{PnpId(edid)[..3]}|{serial:X8}|{ModelName(edid)}";
        }

        internal static string ModelName(ReadOnlySpan<byte> edid)
        {
            if (edid.Length < BaseBlockLength)
            {
                return string.Empty;
            }

            for (int offset = 54; offset <= 108; offset += 18)
            {
                if (edid[offset] == 0 && edid[offset + 1] == 0 && edid[offset + 3] == 0xFC)
                {
                    return Encoding.ASCII.GetString(edid.Slice(offset + 5, 13)).Split('\n')[0].Trim();
                }
            }

            return string.Empty;
        }
    }
}
