// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PowerDisplay.Common.Drivers.DDC
{
    internal static class DdcTransport
    {
        // Dxva2 physical-monitor handles are small integers, so this tag cannot collide with one.
        private const long NvApiHandleTag = 0x4E56_0000_0000_0000;

        // DDC/CI requires the host to wait this long after each message before the next one.
        private const int MinCommandIntervalMs = 50;
        private const int MaxCapabilitiesLength = 4096;

        private static readonly ConcurrentDictionary<IntPtr, NvTarget> NvTargets = new();
        private static long _nextNvHandle;

        internal static IntPtr RegisterNvApiOutput(NvApi.Output output)
        {
            var handle = new IntPtr(NvApiHandleTag | Interlocked.Increment(ref _nextNvHandle));
            NvTargets[handle] = new NvTarget(output);
            return handle;
        }

        internal static bool IsNvApiHandle(IntPtr handle) => NvTargets.ContainsKey(handle);

        internal static bool GetVcpFeature(IntPtr handle, byte code, out uint current, out uint maximum)
        {
            if (!NvTargets.TryGetValue(handle, out var target))
            {
                return PInvoke.GetVCPFeatureAndVCPFeatureReply(handle, code, IntPtr.Zero, out current, out maximum);
            }

            current = 0;
            maximum = 0;
            int error = DdcErrorClassifier.ErrorGraphicsDdcCiInvalidData;
            lock (target.Gate)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (!Send(target, DdcCiFrame.GetVcp(code)))
                    {
                        error = DdcErrorClassifier.ErrorGraphicsI2CErrorTransmittingData;
                        continue;
                    }

                    var reply = new byte[11];
                    if (!NvApi.DdcRead(target.Output, reply))
                    {
                        error = DdcErrorClassifier.ErrorGraphicsI2CErrorReceivingData;
                        continue;
                    }

                    switch (DdcCiFrame.DecodeVcpReply(reply, code, out current, out maximum))
                    {
                        case DdcCiFrame.VcpReplyStatus.Ok:
                            return true;
                        case DdcCiFrame.VcpReplyStatus.Unsupported:
                            Marshal.SetLastPInvokeError(DdcErrorClassifier.ErrorGraphicsDdcCiVcpNotSupported);
                            return false;
                        default:
                            error = DdcErrorClassifier.ErrorGraphicsDdcCiInvalidData;
                            break;
                    }
                }
            }

            Marshal.SetLastPInvokeError(error);
            return false;
        }

        internal static bool SetVcpFeature(IntPtr handle, byte code, uint value)
        {
            if (!NvTargets.TryGetValue(handle, out var target))
            {
                return PInvoke.SetVCPFeature(handle, code, value);
            }

            lock (target.Gate)
            {
                if (Send(target, DdcCiFrame.SetVcp(code, value)))
                {
                    return true;
                }
            }

            Marshal.SetLastPInvokeError(DdcErrorClassifier.ErrorGraphicsI2CErrorTransmittingData);
            return false;
        }

        internal static string? GetNvApiCapabilitiesString(IntPtr handle)
        {
            if (!NvTargets.TryGetValue(handle, out var target))
            {
                return null;
            }

            var caps = new StringBuilder();
            lock (target.Gate)
            {
                int offset = 0;
                while (offset < MaxCapabilitiesLength)
                {
                    var fragment = ReadCapabilitiesFragment(target, offset);
                    if (fragment == null)
                    {
                        return null;
                    }

                    if (fragment.Length == 0)
                    {
                        break;
                    }

                    caps.Append(Encoding.ASCII.GetString(fragment));
                    offset += fragment.Length;
                }
            }

            var result = caps.ToString().TrimEnd('\0');
            return result.Length > 0 ? result : null;
        }

        internal static bool DestroyPhysicalMonitor(IntPtr handle) =>
            NvTargets.TryRemove(handle, out _) || PInvoke.DestroyPhysicalMonitor(handle);

        private static byte[]? ReadCapabilitiesFragment(NvTarget target, int offset)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!Send(target, DdcCiFrame.GetCapabilities(offset)))
                {
                    continue;
                }

                var reply = new byte[38];
                if (NvApi.DdcRead(target.Output, reply) &&
                    DdcCiFrame.DecodeCapabilitiesReply(reply, offset) is byte[] fragment)
                {
                    return fragment;
                }
            }

            return null;
        }

        private static bool Send(NvTarget target, byte[] frame)
        {
            if (target.LastCommandTicks != 0)
            {
                var wait = MinCommandIntervalMs - (int)Stopwatch.GetElapsedTime(target.LastCommandTicks).TotalMilliseconds;
                if (wait > 0)
                {
                    Thread.Sleep(wait);
                }
            }

            bool ok = NvApi.DdcWrite(target.Output, frame);
            target.LastCommandTicks = Stopwatch.GetTimestamp();
            Thread.Sleep(MinCommandIntervalMs);
            return ok;
        }

        private sealed class NvTarget(NvApi.Output output)
        {
            public NvApi.Output Output { get; } = output;

            public object Gate { get; } = new();

            public long LastCommandTicks { get; set; }
        }
    }
}
