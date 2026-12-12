// SPDX-License-Identifier: MIT
// Copyright (C) 2026 nanitaro

namespace Tumiki.Lv2;

/// <summary>LV2 1.18.10 と、そのほかの語彙の URI (使う分だけ)。</summary>
public static class Lv2Uris
{
    const string Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    public const string RdfType = Rdf + "type";
    public const string RdfFirst = Rdf + "first";
    public const string RdfRest = Rdf + "rest";
    public const string RdfNil = Rdf + "nil";
    public const string RdfValue = Rdf + "value";

    const string Rdfs = "http://www.w3.org/2000/01/rdf-schema#";
    public const string RdfsLabel = Rdfs + "label";
    public const string RdfsSeeAlso = Rdfs + "seeAlso";
    public const string RdfsRange = Rdfs + "range";

    const string Xsd = "http://www.w3.org/2001/XMLSchema#";
    public const string XsdInteger = Xsd + "integer";
    public const string XsdInt = Xsd + "int";
    public const string XsdLong = Xsd + "long";
    public const string XsdDecimal = Xsd + "decimal";
    public const string XsdDouble = Xsd + "double";
    public const string XsdFloat = Xsd + "float";
    public const string XsdBoolean = Xsd + "boolean";
    public const string XsdBase64 = Xsd + "base64Binary";

    const string Doap = "http://usefulinc.com/ns/doap#";
    public const string DoapName = Doap + "name";
    public const string DoapMaintainer = Doap + "maintainer";
    public const string DoapDeveloper = Doap + "developer";
    public const string FoafName = "http://xmlns.com/foaf/0.1/name";

    public const string Core = "http://lv2plug.in/ns/lv2core#";
    public const string Plugin = Core + "Plugin";
    public const string InstrumentPlugin = Core + "InstrumentPlugin";
    public const string GeneratorPlugin = Core + "GeneratorPlugin";
    public const string OscillatorPlugin = Core + "OscillatorPlugin";
    public const string MidiPlugin = Core + "MIDIPlugin";
    public const string Binary = Core + "binary";
    public const string Project = Core + "project";
    public const string RequiredFeature = Core + "requiredFeature";
    public const string OptionalFeature = Core + "optionalFeature";
    public const string Port = Core + "port";
    public const string InputPort = Core + "InputPort";
    public const string OutputPort = Core + "OutputPort";
    public const string AudioPort = Core + "AudioPort";
    public const string ControlPort = Core + "ControlPort";
    public const string CvPort = Core + "CVPort";
    public const string Index = Core + "index";
    public const string Symbol = Core + "symbol";
    public const string Name = Core + "name";
    public const string Default = Core + "default";
    public const string Minimum = Core + "minimum";
    public const string Maximum = Core + "maximum";
    public const string PortProperty = Core + "portProperty";
    public const string ScalePoint = Core + "scalePoint";
    public const string Designation = Core + "designation";
    public const string AppliesTo = Core + "appliesTo";
    public const string Parameter = Core + "Parameter";
    public const string Toggled = Core + "toggled";
    public const string Integer = Core + "integer";
    public const string Enumeration = Core + "enumeration";
    public const string SampleRateProperty = Core + "sampleRate";
    public const string ReportsLatency = Core + "reportsLatency";
    public const string ConnectionOptional = Core + "connectionOptional";
    public const string Latency = Core + "latency";
    public const string Enabled = Core + "enabled";
    public const string FreeWheeling = Core + "freeWheeling";
    public const string Control = Core + "control";
    public const string IsLive = Core + "isLive";
    public const string InPlaceBroken = Core + "inPlaceBroken";
    public const string HardRtCapable = Core + "hardRTCapable";

    const string PortProps = "http://lv2plug.in/ns/ext/port-props#";
    public const string Logarithmic = PortProps + "logarithmic";
    public const string NotOnGui = PortProps + "notOnGUI";

    public const string UnitsUnit = "http://lv2plug.in/ns/extensions/units#unit";
    public const string UnitsSymbol = "http://lv2plug.in/ns/extensions/units#symbol";
    public const string Units = "http://lv2plug.in/ns/extensions/units#";

    public const string UridMap = "http://lv2plug.in/ns/ext/urid#map";
    public const string UridUnmap = "http://lv2plug.in/ns/ext/urid#unmap";

    public const string Atom = "http://lv2plug.in/ns/ext/atom#";
    public const string AtomPort = Atom + "AtomPort";
    public const string AtomBufferType = Atom + "bufferType";
    public const string AtomSupports = Atom + "supports";
    public const string AtomInt = Atom + "Int";
    public const string AtomLong = Atom + "Long";
    public const string AtomFloat = Atom + "Float";
    public const string AtomDouble = Atom + "Double";
    public const string AtomBool = Atom + "Bool";
    public const string AtomString = Atom + "String";
    public const string AtomPath = Atom + "Path";
    public const string AtomUri = Atom + "URI";
    public const string AtomUrid = Atom + "URID";
    public const string AtomChunk = Atom + "Chunk";
    public const string AtomLiteral = Atom + "Literal";
    public const string AtomObject = Atom + "Object";
    public const string AtomBlank = Atom + "Blank";
    public const string AtomResource = Atom + "Resource";
    public const string AtomProperty = Atom + "Property";
    public const string AtomTuple = Atom + "Tuple";
    public const string AtomVector = Atom + "Vector";
    public const string AtomSequence = Atom + "Sequence";
    public const string AtomChildType = Atom + "childType";
    public const string AtomEventTransfer = Atom + "eventTransfer";
    public const string AtomAtomTransfer = Atom + "atomTransfer";
    public const string AtomFrameTime = Atom + "frameTime";

    public const string MidiEvent = "http://lv2plug.in/ns/ext/midi#MidiEvent";

    const string Time = "http://lv2plug.in/ns/ext/time#";
    public const string TimePosition = Time + "Position";
    public const string TimeFrame = Time + "frame";
    public const string TimeSpeed = Time + "speed";
    public const string TimeBar = Time + "bar";
    public const string TimeBarBeat = Time + "barBeat";
    public const string TimeBeat = Time + "beat";
    public const string TimeBeatUnit = Time + "beatUnit";
    public const string TimeBeatsPerBar = Time + "beatsPerBar";
    public const string TimeBeatsPerMinute = Time + "beatsPerMinute";

    const string Patch = "http://lv2plug.in/ns/ext/patch#";
    public const string PatchMessage = Patch + "Message";
    public const string PatchGet = Patch + "Get";
    public const string PatchSet = Patch + "Set";
    public const string PatchPut = Patch + "Put";
    public const string PatchProperty = Patch + "property";
    public const string PatchValue = Patch + "value";
    public const string PatchBody = Patch + "body";
    public const string PatchSubject = Patch + "subject";
    public const string PatchWritable = Patch + "writable";
    public const string PatchReadable = Patch + "readable";

    public const string Options = "http://lv2plug.in/ns/ext/options#options";
    public const string RequiredOption = "http://lv2plug.in/ns/ext/options#requiredOption";
    public const string SupportedOption = "http://lv2plug.in/ns/ext/options#supportedOption";

    const string BufSize = "http://lv2plug.in/ns/ext/buf-size#";
    public const string BoundedBlockLength = BufSize + "boundedBlockLength";
    public const string MinBlockLength = BufSize + "minBlockLength";
    public const string MaxBlockLength = BufSize + "maxBlockLength";
    public const string NominalBlockLength = BufSize + "nominalBlockLength";
    public const string SequenceSize = BufSize + "sequenceSize";
    public const string ParamSampleRate = "http://lv2plug.in/ns/ext/parameters#sampleRate";

    public const string ResizePortMinimumSize = "http://lv2plug.in/ns/ext/resize-port#minimumSize";

    public const string WorkerSchedule = "http://lv2plug.in/ns/ext/worker#schedule";
    public const string WorkerInterface = "http://lv2plug.in/ns/ext/worker#interface";

    const string State = "http://lv2plug.in/ns/ext/state#";
    public const string StateState = State + "state";
    public const string StateInterface = State + "interface";
    public const string StateLoadDefault = State + "loadDefaultState";
    public const string StateMapPath = State + "mapPath";
    public const string StateFreePath = State + "freePath";
    public const string StateThreadSafeRestore = State + "threadSafeRestore";

    const string Log = "http://lv2plug.in/ns/ext/log#";
    public const string LogLog = Log + "log";
    public const string LogError = Log + "Error";
    public const string LogWarning = Log + "Warning";
    public const string LogNote = Log + "Note";
    public const string LogTrace = Log + "Trace";

    const string Pset = "http://lv2plug.in/ns/ext/presets#";
    public const string Preset = Pset + "Preset";
    public const string PresetValue = Pset + "value";

    const string Ui = "http://lv2plug.in/ns/extensions/ui#";
    public const string UiUi = Ui + "ui";
    public const string UiBinary = Ui + "binary";
    public const string UiWindows = Ui + "WindowsUI";
    public const string UiParent = Ui + "parent";
    public const string UiResize = Ui + "resize";
    public const string UiIdleInterface = Ui + "idleInterface";
    public const string UiPortMap = Ui + "portMap";
    public const string UiPortSubscribe = Ui + "portSubscribe";
    public const string UiTouch = Ui + "touch";
    public const string UiNoUserResize = Ui + "noUserResize";
    public const string UiFixedSize = Ui + "fixedSize";
    public const string UiMakeResident = Ui + "makeResident";
    public const string UiScaleFactor = Ui + "scaleFactor";
    public const string UiUpdateRate = Ui + "updateRate";
    public const string UiFloatProtocol = Ui + "floatProtocol";

    public const string InstanceAccess = "http://lv2plug.in/ns/ext/instance-access";
    public const string DataAccess = "http://lv2plug.in/ns/ext/data-access";

    public const string ProgramsInterface = "http://kxstudio.sf.net/ns/lv2ext/programs#Interface";
    public const string ProgramsUiInterface = "http://kxstudio.sf.net/ns/lv2ext/programs#UIInterface";
}
