// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ManagedCommon;
using PowerDisplay.Common.Models;
using PowerDisplay.Common.Services;
using Monitor = PowerDisplay.Common.Models.Monitor;
using PHYSICAL_MONITOR = PowerDisplay.Common.Drivers.PhysicalMonitor;

namespace PowerDisplay.Common.Drivers.DDC
{
    public partial class DdcCiController
    {
        private readonly MonitorBlacklistService _nvApiBlacklist = new();

        private async Task<List<Monitor>> DiscoverNvApiOutputsAsync(
            IReadOnlyList<Monitor> discovered,
            int firstMonitorNumber,
            CancellationToken cancellationToken)
        {
            var monitors = new List<Monitor>();
            if (!NvApi.TryInitialize())
            {
                return monitors;
            }

            List<NvApi.ConnectedDisplay> displays;
            try
            {
                displays = NvApi.GetConnectedDisplays();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Logger.LogWarning($"NVAPI: enumerating displays failed: {ex.Message}");
                return monitors;
            }

            var coveredPanels = new HashSet<string>(StringComparer.Ordinal);
            foreach (var monitor in discovered)
            {
                if (NvApi.GetDisplayIdByGdiName(monitor.GdiDeviceName) is uint id &&
                    NvApi.GetOutput(id) is NvApi.Output output &&
                    NvApi.GetEdid(output) is byte[] edid)
                {
                    coveredPanels.Add(EdidIdentity.PanelKey(edid));
                }
            }

            var inactiveTargets = DisplayConfigInventory.GetInactiveTargets();
            int monitorNumber = firstMonitorNumber;

            foreach (var display in displays.Where(d => !d.IsActive))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (NvApi.GetOutput(display.DisplayId) is not NvApi.Output output ||
                    NvApi.GetEdid(output) is not byte[] edid)
                {
                    continue;
                }

                var panelKey = EdidIdentity.PanelKey(edid);
                var pnpId = EdidIdentity.PnpId(edid);
                if (coveredPanels.Contains(panelKey))
                {
                    Logger.LogInfo($"NVAPI: [{pnpId}] skipped, panel already controlled through another input");
                    continue;
                }

                var matches = inactiveTargets
                    .Where(t => string.Equals(MonitorIdentity.EdidIdFromMonitorId(t.DevicePath), pnpId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var info = new MonitorDisplayInfo
                {
                    DevicePath = matches.Count == 1 ? matches[0].DevicePath : $@"\\?\DISPLAY#{pnpId}#NVAPI{display.DisplayId:X8}",
                    FriendlyName = matches.Count == 1 ? matches[0].FriendlyName : EdidIdentity.ModelName(edid),
                    GdiDeviceName = string.Empty,
                    MonitorNumber = monitorNumber,
                };

                if (_nvApiBlacklist.IsBlocked(info.DevicePath))
                {
                    continue;
                }

                var monitorId = DeriveMonitorId(info);
                var physical = new PHYSICAL_MONITOR { HPhysicalMonitor = DdcTransport.RegisterNvApiOutput(output) };
                Logger.LogInfo($"NVAPI: probing inactive output [EdidId={pnpId}] [FriendlyName='{info.FriendlyName}'] [DevicePath={info.DevicePath}]");

                var evidence = await FetchCapabilitiesWithFallbackAsync(physical.HPhysicalMonitor, monitorId, cancellationToken);
                var built = evidence.Capabilities == null
                    ? null
                    : await Task.Run(() => BuildMonitorFromPhysical(physical, info, monitorId, evidence), cancellationToken);

                if (built == null)
                {
                    Logger.LogInfo($"NVAPI: [{pnpId}] did not answer DDC/CI");
                    DdcTransport.DestroyPhysicalMonitor(physical.HPhysicalMonitor);
                    continue;
                }

                coveredPanels.Add(panelKey);
                monitors.Add(built);
                monitorNumber++;
            }

            return monitors;
        }
    }
}
