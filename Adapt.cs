using System;
using System.Linq;
using System.IO;
using Mono.Cecil;
using Mono.Cecil.Cil;

var source = args[0];
var output = args[1];
var voice = ModuleDefinition.ReadModule(Path.Combine(output, "MacVoice.dll")).GetType("MacVoice");
var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(source);
resolver.AddSearchDirectory(output);
var options = new ReaderParameters { AssemblyResolver = resolver };
var assembly = ModuleDefinition.ReadModule(Path.Combine(source, "Assembly-CSharp.dll"), options);
var worker = assembly.GetType("Kolkata.QwenTts.QwenWorkerClient");
var field = new FieldDefinition("macVoice", FieldAttributes.Private, assembly.ImportReference(voice));
worker.Fields.Add(field);
MethodDefinition Target(string name) => worker.Methods.Single(m => m.Name == name);
MethodReference Method(string name) => assembly.ImportReference(voice.Methods.Single(m => m.Name == name));
ILProcessor Empty(MethodDefinition m) {
    m.Body.Instructions.Clear();
    m.Body.ExceptionHandlers.Clear();
    m.Body.Variables.Clear();
    return m.Body.GetILProcessor();
}
var constructor = Target(".ctor");
var baseCall = (MethodReference)constructor.Body.Instructions.First(x => x.OpCode == OpCodes.Call).Operand;
var il = Empty(constructor);
il.Emit(OpCodes.Ldarg_0);
il.Emit(OpCodes.Call, baseCall);
il.Emit(OpCodes.Ldarg_0);
il.Emit(OpCodes.Newobj, Method(".ctor"));
il.Emit(OpCodes.Stfld, field);
il.Emit(OpCodes.Ret);
foreach (string name in new[]{"TryChooseBackend", "Load", "Synthesize", "Dispose"}) {
    var method = Target(name);
    il = Empty(method);
    if (!method.IsStatic) {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
    }
    foreach (var arg in method.Parameters) il.Emit(OpCodes.Ldarg, arg);
    il.Emit(method.IsStatic ? OpCodes.Call : OpCodes.Callvirt, Method(name == "TryChooseBackend" ? "Choose" : name));
    if (name == "Load") {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldstr, "metal");
        il.Emit(OpCodes.Call, Target("set_Backend"));
    }
    il.Emit(OpCodes.Ret);
}
var initialize = assembly.GetType("Kolkata.QwenTts.QwenTtsModels").Methods.Single(m => m.Name == "Initialize");
var validate = assembly.GetType("Kolkata.QwenTts.QwenRuntimeFiles").Methods.Single(m => m.Name == "Validate");
il = Empty(validate);
il.Emit(OpCodes.Ldarg_0);
il.Emit(OpCodes.Call, Method("CheckRuntime"));
il.Emit(OpCodes.Ret);
var pathOp = initialize.Body.Instructions.Last(op => op.Operand is MethodReference mr && mr.Name == "get_persistentDataPath");
var path = (MethodReference)pathOp.Operand;
var streaming = new MethodReference("get_streamingAssetsPath", assembly.TypeSystem.String, path.DeclaringType);
pathOp.Operand = streaming;
var desktop = assembly.GetType("Kolkata.UI.KolkataOsController").NestedTypes
    .Single(t => t.Name.StartsWith("<InitializeAsync>")).Methods.Single(m => m.Name == "MoveNext");
var ready = desktop.Body.Instructions.Single(op => op.OpCode == OpCodes.Stfld &&
    op.Operand is FieldReference f && f.Name == "m_desktopInitialized");
il = desktop.Body.GetILProcessor();
il.InsertAfter(ready, il.Create(OpCodes.Call, Method("DesktopReady")));

var submit = assembly.GetType("KolkataPlayerVoice").Methods.Single(m => m.Name == "SubmitTranscript");
il = submit.Body.GetILProcessor();
var entry = submit.Body.Instructions.First();
il.InsertBefore(entry, il.Create(OpCodes.Ldarg, submit.Parameters.Single(p => p.Name == "typed")));
il.InsertBefore(entry, il.Create(OpCodes.Call, Method("Submitted")));

// Keep the game's ownership, cancellation and filler settings checks.
var filler = assembly.GetType("VictimCall").NestedTypes.Single(t => t.Name.StartsWith("<SendDelayedResponseFiller>"))
    .Methods.Single(m => m.Name == "MoveNext");
var wait = filler.Body.Instructions.Single(op => op.Operand is double seconds && seconds == 1.0);
filler.Body.GetILProcessor().InsertAfter(wait, Instruction.Create(OpCodes.Call, Method("FillerDelay")));

var response = assembly.GetType("NetworkedCall").NestedTypes.Single(t => t.Name.StartsWith("<ServerProcessPromptQueueAsync>"))
    .Methods.Single(m => m.Name == "MoveNext");
var returned = response.Body.Instructions.Single(op => op.Operand as string == "AI_RESPONSE_RETURNED");
response.Body.GetILProcessor().InsertAfter(returned, Instruction.Create(OpCodes.Call, Method("ResponseReceived")));

var speaker = assembly.GetType("PocketTtsSingleton");
var frame = speaker.Methods.Single(m => m.Name == "HandleFrameGenerated");
var request = speaker.Fields.Single(f => f.Name == "currentRequest");
var isFiller = request.FieldType.Resolve().Fields.Single(f => f.Name == "IsFiller");
var firstAudio = frame.Body.Instructions.Single(op => op.OpCode == OpCodes.Stfld &&
    op.Operand is FieldReference f && f.Name == "FirstAudioAt");
// The first-frame guard now jumps over the timing hook as well as the log.
var skipFirst = frame.Body.Instructions.Single(op => op.OpCode == OpCodes.Bge_Un_S &&
    op.Offset < firstAudio.Offset && ((Instruction)op.Operand).Offset > firstAudio.Offset);
skipFirst.OpCode = OpCodes.Bge_Un;
il = frame.Body.GetILProcessor();
var owner = il.Create(OpCodes.Ldarg_0);
var current = il.Create(OpCodes.Ldfld, request);
var kind = il.Create(OpCodes.Ldfld, isFiller);
il.InsertAfter(firstAudio, owner);
il.InsertAfter(owner, current);
il.InsertAfter(current, kind);
il.InsertAfter(kind, il.Create(OpCodes.Call, Method("FirstAudio")));
assembly.Write(Path.Combine(output, "Assembly-CSharp.dll"));
var speech = ModuleDefinition.ReadModule(Path.Combine(source, "ScriptsAssDef.dll"), options);
var model = speech.GetType("WhisperModel");
var transcribe = model.Methods.Single(m => m.Name == "GetTextAsync");
MethodReference VoiceMethod(string name) => speech.ImportReference(voice.Methods.Single(m => m.Name == name));
var loader = model.NestedTypes.SelectMany(t => t.Methods).Single(m => m.Name == "<LoadAsync>b__0");
il = Empty(loader);
il.Emit(OpCodes.Ldarg_0);
il.Emit(OpCodes.Ldfld, loader.DeclaringType.Fields.Single(f => f.Name == "path"));
il.Emit(OpCodes.Call, VoiceMethod("OpenWhisper"));
il.Emit(OpCodes.Newobj, model.Methods.Single(m => m.Name == ".ctor"));
il.Emit(OpCodes.Ret);
var release = model.NestedTypes.Single(t => t.Name == "Context").Methods.Single(m => m.Name == "ReleaseHandle");
var free = release.Body.Instructions.Single(op => op.Operand is MethodReference mr && mr.Name == "whisper_free");
free.Operand = VoiceMethod("CloseWhisper");
il = Empty(transcribe);
il.Emit(OpCodes.Ldarg_0);
il.Emit(OpCodes.Ldfld, model.Fields.Single(f => f.Name == "context"));
il.Emit(OpCodes.Ldarg_1);
il.Emit(OpCodes.Ldarg_2);
il.Emit(OpCodes.Call, VoiceMethod("Recognize"));
il.Emit(OpCodes.Ret);
var compatibility = speech.GetType("WindowsSpeechCompatibility");
// Preserve the original provider IDs and translated model names. Only the
// two local Whisper entries go through the Qwen3-ASR adapter.
foreach (var name in new[] { "RecognitionLabel", "RecognitionDescription" }) {
    var format = compatibility.Methods.Single(m => m.Name == name);
    il = format.Body.GetILProcessor();
    var result = format.Body.Instructions.Last();
    il.InsertBefore(result, il.Create(OpCodes.Ldarg_0));
    if (name == "RecognitionDescription")
        il.InsertBefore(result, il.Create(OpCodes.Call, speech.GetType("LanguageManager").Methods.Single(m => m.Name == "get_EffectiveCode")));
    il.InsertBefore(result, il.Create(OpCodes.Call, VoiceMethod(name)));
}
var memory = compatibility.Methods.Single(m => m.Name == "AvailableSpeechMemoryMiB" && m.Parameters.Count == 2);
il = Empty(memory);
il.Emit(OpCodes.Ldarg_0);
il.Emit(OpCodes.Ldarg_1);
il.Emit(OpCodes.Call, speech.ImportReference(voice.Methods.Single(m => m.Name == "AvailableMemory")));
il.Emit(OpCodes.Ret);
foreach (string name in new[]{"get_IsWhisperHardwareSupported", "get_HasAvx2", "get_UseIsolatedWhisper", "get_PreferMoonshine", "UseMoonshine"}) {
    il = Empty(compatibility.Methods.Single(m => m.Name == name));
    il.Emit(name == "get_IsWhisperHardwareSupported" ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Ret);
}
foreach (var method in compatibility.Methods.Where(m => m.Name == "EnsureWhisperAvailable" || m.Name == "RequireWhisperMemory" && m.Parameters.Count == 1)) {
    il = Empty(method);
    if (method.Parameters.Count == 1) il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Call, speech.ImportReference(voice.Methods.Single(m =>
        m.Name == (method.Parameters.Count == 1 ? "CheckMemory" : "CheckWhisper"))));
    il.Emit(OpCodes.Ret);
}
var setup = compatibility.Methods.Single(m => m.Name == "Initialize");
var onnx = setup.Body.Instructions.Single(op => op.Operand as string == "onnxruntime.dll");
// Moonshine's bundled ONNX runtime is Windows-only. Continue with the native Whisper backend.
onnx.OpCode = OpCodes.Ret;
onnx.Operand = null;
while (onnx.Next != null) setup.Body.Instructions.Remove(onnx.Next);
foreach (var op in setup.Body.Instructions.Where(op => op.Operand is Instruction target && target.Offset > onnx.Offset))
    op.Operand = onnx;
var initRecognizer = speech.GetType("WhisperVcPipeline").NestedTypes.Single(t => t.Name.StartsWith("<InitializeRecognizer>"));
var delay = initRecognizer.Methods.Single(m => m.Name == "MoveNext").Body.Instructions.Single(op => op.Operand is int ms && ms == 15000);
delay.Operand = 45000;
var pipeline = speech.GetType("WhisperVcPipeline");
var process = pipeline.Methods.Single(m => m.Name == "ProcessFrame");
var silence = process.Body.Instructions.Single(op => op.Operand is FieldReference f && f.Name == "silenceToFinalizeSeconds");
var inference = pipeline.Methods.Single(m => m.Name == "QueueInference");
var language = (MethodReference)inference.Body.Instructions.First().Operand;
var code = (FieldReference)inference.Body.Instructions[1].Operand;
var trailing = pipeline.Fields.Single(f => f.Name == "trailingSilenceSamples");
var buffer = pipeline.Fields.Single(f => f.Name == "utteranceBuffer");
il = process.Body.GetILProcessor();
var threshold = silence.Next;
il.InsertBefore(threshold, il.Create(OpCodes.Ldarg_0));
il.InsertBefore(threshold, il.Create(OpCodes.Ldfld, trailing));
il.InsertBefore(threshold, il.Create(OpCodes.Ldarg_0));
il.InsertBefore(threshold, il.Create(OpCodes.Ldfld, buffer));
il.InsertBefore(threshold, il.Create(OpCodes.Call, language));
il.InsertBefore(threshold, il.Create(OpCodes.Ldfld, code));
il.InsertBefore(threshold, il.Create(OpCodes.Call, VoiceMethod("ResponsePause")));

// Qwen previews run during silence. Keep the original partial updates
// when the local Qwen model is missing.
il = inference.Body.GetILProcessor();
var original = inference.Body.Instructions.First();
il.InsertBefore(original, il.Create(OpCodes.Ldarg_2));
il.InsertBefore(original, il.Create(OpCodes.Brtrue_S, original));
il.InsertBefore(original, il.Create(OpCodes.Call, VoiceMethod("AllowPartial")));
il.InsertBefore(original, il.Create(OpCodes.Brtrue_S, original));
il.InsertBefore(original, il.Create(OpCodes.Ret));
var finalize = pipeline.Methods.Single(m => m.Name == "FinalizeUtterance");
var retainedSilence = finalize.Body.Instructions.Single(op => op.Operand is float seconds && seconds == 0.4f);
retainedSilence.Operand = 0.25f;
var queued = finalize.Body.Instructions.Single(op => op.Operand is MethodReference m && m.Name == "QueueInference");
il = finalize.Body.GetILProcessor();
var instance = il.Create(OpCodes.Ldarg_0);
var samples = il.Create(OpCodes.Ldfld, trailing);
il.InsertAfter(queued, instance);
il.InsertAfter(instance, samples);
il.InsertAfter(samples, il.Create(OpCodes.Call, VoiceMethod("UtteranceEnded")));
speech.Write(Path.Combine(output, "ScriptsAssDef.dll"));
var addresses = ModuleDefinition.ReadModule(Path.Combine(source, "Unity.Addressables.dll"), options);
var resolve = addresses.GetType("UnityEngine.AddressableAssets.AddressablesImpl").Methods.Single(m => m.Name == "ResolveInternalId");
var evaluate = (MethodReference)resolve.Body.Instructions.Single(op => op.Operand is MethodReference mr && mr.Name == "EvaluateString").Operand;
// Unity's Windows path length workaround drops the bundle root on macOS.
il = Empty(resolve);
il.Emit(OpCodes.Ldarg_1);
il.Emit(OpCodes.Call, evaluate);
il.Emit(OpCodes.Ret);
addresses.Write(Path.Combine(output, "Unity.Addressables.dll"));
var chat = ModuleDefinition.ReadModule(Path.Combine(source, "MetaVoiceChat.Core.dll"), options);
var channel = chat.GetType("MetaVoiceChat.Core.NetEQ.OnAudioFilterReadVcOutput");
var filter = channel.Methods.Single(m => m.Name == "OnAudioFilterRead");
var rmsWrite = filter.Body.Instructions.Single(op => op.Operand is MethodReference mr &&
    mr.Name == "Write" && mr.Parameters[0].ParameterType.FullName == "System.Single&" &&
    op.Previous.OpCode == OpCodes.Ldloc_0);
il = filter.Body.GetILProcessor();
var sample = il.Create(OpCodes.Ldloc_0);
il.InsertAfter(rmsWrite, sample);
il.InsertAfter(sample, il.Create(OpCodes.Call, chat.ImportReference(voice.Methods.Single(m => m.Name == "SpeakerOutput"))));
chat.Write(Path.Combine(output, "MetaVoiceChat.Core.dll"));
Console.WriteLine("Prepared native speech adapters.");
