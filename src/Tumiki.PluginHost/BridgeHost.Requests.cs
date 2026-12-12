// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

using System.Text.Json.Nodes;
using Tumiki.Audio.Engine;
using Tumiki.Audio.Nodes;
using Tumiki.Bridge;

namespace Tumiki.PluginHost;

internal sealed partial class BridgeHost
{
    byte[] Handle(BridgeOp op, byte[] payload)
    {
        switch (op)
        {
            case BridgeOp.Init:
                return BridgeJson.Write(Init(BridgeJson.Read<InitRequest>(payload)));

            case BridgeOp.Prepare:
            {
                var request = BridgeJson.Read<PrepareRequest>(payload);
                if (_audio != null) _audio.SampleRate = request.SampleRate;
                _node?.Prepare(new EngineFormat(request.SampleRate, request.MaxFrames));
                return BridgeJson.Empty;
            }

            case BridgeOp.CaptureState:
            {
                var settings = new JsonObject();
                (_node as IStatefulNode)?.CaptureState(settings);
                return BridgeJson.Write(new SettingsDto(settings.ToJsonString()));
            }

            case BridgeOp.TryApplySettings:
            {
                var settings = JsonNode.Parse(BridgeJson.Read<SettingsDto>(payload).Json)!.AsObject();
                return BridgeJson.Write(new TextDto(_node!.TryApplySettings(settings) ? "true" : "false"));
            }

            case BridgeOp.SavePreset:
                _plugin!.SavePreset(BridgeJson.Read<PathDto>(payload).Path);
                return BridgeJson.Write(new TextDto(null));

            case BridgeOp.LoadPreset:
                _plugin!.LoadPreset(BridgeJson.Read<PathDto>(payload).Path);
                return BridgeJson.Write(new TextDto(null));

            case BridgeOp.OpenEditor:
            {
                var request = BridgeJson.Read<OpenEditorRequest>(payload);
                return BridgeJson.Write(new TextDto(_editor.Open(_plugin!, request.OwnerWindow, request.ScaleMode, request.ShowPrograms)));
            }

            case BridgeOp.CloseEditor:
                _editor.Close();
                return BridgeJson.Write(new TextDto(null));

            case BridgeOp.GetStatus:
                return BridgeJson.Write(Status());

            case BridgeOp.BeginLearn:
                _plugin!.ControlSurface.BeginLearn(BridgeJson.Read<KeyDto>(payload).Key);
                return BridgeJson.Empty;

            case BridgeOp.CancelLearn:
                _plugin!.ControlSurface.CancelLearn();
                return BridgeJson.Empty;

            case BridgeOp.TakeLearned:
            {
                var learned = _plugin!.ControlSurface.TryTakeLearned(out var channel, out var controller);
                return BridgeJson.Write(new LearnedDto(learned, channel, controller));
            }

            case BridgeOp.GetParameters:
                return BridgeJson.Write(_plugin!.GetParameters().Select(p => new ParameterDto(p.Key, p.Name)).ToList());

            case BridgeOp.GetParameterValues:
                return BridgeJson.Write(_plugin!.GetParameterValues().Select(p => new ParameterValueDto(p.Key, p.Name, p.Value, p.Display, p.Steps)).ToList());

            case BridgeOp.SetParameterValue:
            {
                var request = BridgeJson.Read<SetParameterRequest>(payload);
                _plugin!.SetParameterValue(request.Key, request.Value);
                return BridgeJson.Empty;
            }

            case BridgeOp.SaveStateBytes:
                return BridgeJson.Write(new BytesDto(_plugin!.SaveState() is { } bytes ? Convert.ToBase64String(bytes) : null));

            case BridgeOp.ConnectionsChanged:
            {
                var connections = BridgeJson.Read<ConnectionsDto>(payload);
                (_node as IConnectionAwareNode)?.OnConnectionsChanged(connections.Inputs.ToHashSet(), connections.Outputs.ToHashSet());
                return BridgeJson.Write(new TextDto(null));
            }

            case BridgeOp.EngineStopped:
                (_node as IEngineStopAwareNode)?.OnEngineStopped();
                return BridgeJson.Write(new TextDto(null));

            case BridgeOp.Panic:
                (_node as IPanicAwareNode)?.Panic();
                return BridgeJson.Write(new TextDto(null));

            case BridgeOp.Shutdown:
                _dispatcher.BeginInvoke(() => _app.Shutdown());
                return BridgeJson.Empty;

            default:
                throw new InvalidOperationException($"未対応の操作です: {op}");
        }
    }
}
