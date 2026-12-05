// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ManagedCommon;

namespace PowerDisplay.Common.Drivers.DDC
{
    internal static class NvApi
    {
        // Function ids from NVIDIA's public nvapi_interface.h; they are stable across drivers.
        private const uint IdInitialize = 0x0150E828;
        private const uint IdEnumPhysicalGpus = 0xE5AC921F;
        private const uint IdGetConnectedDisplayIds = 0x0078DBA2;
        private const uint IdGetGpuAndOutputIdFromDisplayId = 0x112BA1A5;
        private const uint IdGetDisplayIdByDisplayName = 0xAE457190;
        private const uint IdGetEdid = 0x37D32E69;
        private const uint IdI2CRead = 0x2FDE12C5;
        private const uint IdI2CWrite = 0xE812EB07;

        private const uint ConnectedIdsFlagUncached = 0x1;
        private const uint DisplayIdFlagActive = 1u << 2;
        private const uint DisplayIdFlagConnected = 1u << 6;

        private static readonly object InitLock = new();
        private static bool _initAttempted;
        private static bool _available;

        private static EnumPhysicalGpusFn? _enumPhysicalGpus;
        private static GetConnectedDisplayIdsFn? _getConnectedDisplayIds;
        private static GetGpuAndOutputIdFromDisplayIdFn? _getGpuAndOutputId;
        private static GetDisplayIdByDisplayNameFn? _getDisplayIdByName;
        private static GetEdidFn? _getEdid;
        private static I2CFn? _i2cRead;
        private static I2CFn? _i2cWrite;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int InitializeFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int EnumPhysicalGpusFn([Out] IntPtr[] handles, out int count);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetConnectedDisplayIdsFn(IntPtr gpu, [In, Out] NvDisplayIds[]? ids, ref uint count, uint flags);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetGpuAndOutputIdFromDisplayIdFn(uint displayId, out IntPtr gpu, out uint outputId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        private delegate int GetDisplayIdByDisplayNameFn([MarshalAs(UnmanagedType.LPStr)] string displayName, out uint displayId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetEdidFn(IntPtr gpu, uint outputId, ref NvEdidV1 edid);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int I2CFn(IntPtr gpu, ref NvI2CInfoV3 info);

        [StructLayout(LayoutKind.Sequential)]
        private struct NvDisplayIds
        {
            public uint Version;
            public int ConnectorType;
            public uint DisplayId;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private unsafe struct NvEdidV1
        {
            public uint Version;
            public fixed byte Data[256];
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NvI2CInfoV3
        {
            public uint Version;
            public uint DisplayMask;
            public byte IsDdcPort;
            public byte I2cDevAddress;
            public IntPtr RegAddress;
            public uint RegAddrSize;
            public IntPtr Data;
            public uint Size;
            public uint I2cSpeed;
            public int I2cSpeedKhz;
            public byte PortId;
            public uint IsPortIdSet;
        }

        internal readonly record struct ConnectedDisplay(uint DisplayId, bool IsActive);

        internal readonly record struct Output(IntPtr Gpu, uint OutputMask);

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr QueryInterface(uint id);

        private static uint MakeVersion<T>(int version) => (uint)Marshal.SizeOf<T>() | ((uint)version << 16);

        private static T? Resolve<T>(uint id)
            where T : Delegate
        {
            var p = QueryInterface(id);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
        }

        internal static bool TryInitialize()
        {
            lock (InitLock)
            {
                if (_initAttempted)
                {
                    return _available;
                }

                _initAttempted = true;
                try
                {
                    var init = Resolve<InitializeFn>(IdInitialize);
                    if (init == null || init() != 0)
                    {
                        Logger.LogInfo("NVAPI: not available (initialize failed)");
                        return false;
                    }

                    _enumPhysicalGpus = Resolve<EnumPhysicalGpusFn>(IdEnumPhysicalGpus);
                    _getConnectedDisplayIds = Resolve<GetConnectedDisplayIdsFn>(IdGetConnectedDisplayIds);
                    _getGpuAndOutputId = Resolve<GetGpuAndOutputIdFromDisplayIdFn>(IdGetGpuAndOutputIdFromDisplayId);
                    _getDisplayIdByName = Resolve<GetDisplayIdByDisplayNameFn>(IdGetDisplayIdByDisplayName);
                    _getEdid = Resolve<GetEdidFn>(IdGetEdid);
                    _i2cRead = Resolve<I2CFn>(IdI2CRead);
                    _i2cWrite = Resolve<I2CFn>(IdI2CWrite);

                    _available = _enumPhysicalGpus != null && _getConnectedDisplayIds != null &&
                        _getGpuAndOutputId != null && _getEdid != null && _i2cRead != null && _i2cWrite != null;
                    Logger.LogInfo($"NVAPI: initialized, available={_available}");
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    Logger.LogInfo($"NVAPI: not available ({ex.GetType().Name})");
                    _available = false;
                }

                return _available;
            }
        }

        internal static List<ConnectedDisplay> GetConnectedDisplays()
        {
            var result = new List<ConnectedDisplay>();
            var gpus = new IntPtr[64];
            if (_enumPhysicalGpus!(gpus, out int gpuCount) != 0)
            {
                return result;
            }

            for (int g = 0; g < gpuCount; g++)
            {
                uint count = 0;
                if (_getConnectedDisplayIds!(gpus[g], null, ref count, ConnectedIdsFlagUncached) != 0 || count == 0)
                {
                    continue;
                }

                var ids = new NvDisplayIds[count];
                for (int i = 0; i < count; i++)
                {
                    ids[i].Version = MakeVersion<NvDisplayIds>(3);
                }

                if (_getConnectedDisplayIds(gpus[g], ids, ref count, ConnectedIdsFlagUncached) != 0)
                {
                    continue;
                }

                for (int i = 0; i < count; i++)
                {
                    if ((ids[i].Flags & DisplayIdFlagConnected) != 0)
                    {
                        result.Add(new ConnectedDisplay(ids[i].DisplayId, (ids[i].Flags & DisplayIdFlagActive) != 0));
                    }
                }
            }

            return result;
        }

        internal static Output? GetOutput(uint displayId) =>
            _getGpuAndOutputId!(displayId, out var gpu, out var mask) == 0 ? new Output(gpu, mask) : null;

        internal static uint? GetDisplayIdByGdiName(string gdiDeviceName)
        {
            if (_getDisplayIdByName == null || string.IsNullOrEmpty(gdiDeviceName))
            {
                return null;
            }

            return _getDisplayIdByName(gdiDeviceName, out var id) == 0 ? id : null;
        }

        internal static unsafe byte[]? GetEdid(Output output)
        {
            var edid = new NvEdidV1 { Version = MakeVersion<NvEdidV1>(1) };
            if (_getEdid!(output.Gpu, output.OutputMask, ref edid) != 0)
            {
                return null;
            }

            var bytes = new byte[128];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = edid.Data[i];
            }

            return bytes;
        }

        internal static bool DdcWrite(Output output, byte[] payload) =>
            Transfer(_i2cWrite!, output, DdcCiFrame.HostAddress, payload);

        internal static bool DdcRead(Output output, byte[] buffer) =>
            Transfer(_i2cRead!, output, null, buffer);

        private static bool Transfer(I2CFn fn, Output output, byte? register, byte[] buffer)
        {
            var reg = new byte[] { register ?? 0 };
            var regHandle = GCHandle.Alloc(reg, GCHandleType.Pinned);
            var dataHandle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                var info = new NvI2CInfoV3
                {
                    Version = MakeVersion<NvI2CInfoV3>(3),
                    DisplayMask = output.OutputMask,
                    IsDdcPort = 1,
                    I2cDevAddress = DdcCiFrame.DisplayAddress,
                    RegAddress = register.HasValue ? regHandle.AddrOfPinnedObject() : IntPtr.Zero,
                    RegAddrSize = register.HasValue ? 1u : 0u,
                    Data = dataHandle.AddrOfPinnedObject(),
                    Size = (uint)buffer.Length,
                    I2cSpeed = 0xFFFF,
                    I2cSpeedKhz = 0,
                };
                return fn(output.Gpu, ref info) == 0;
            }
            finally
            {
                regHandle.Free();
                dataHandle.Free();
            }
        }
    }
}
