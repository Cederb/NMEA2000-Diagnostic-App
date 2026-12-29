using System.Linq;

namespace Nmea.Diagnostics;

internal static partial class AgentTools
{
    static Tool CreateEditTool()=>new("patch","Edit one private replay packet in memory.",false,[
        sequence,new("offset","integer","Zero-based byte offset within this packet.",true,0,63),
        Text("hex","Contiguous hexadecimal bytes to replace at the offset.",true)]);
    static Tool CreateStimulusTool()=>new("stimulus","Virtual timed field.",false,[
        Text("stimulus","One simulated channel.",true,EquipmentTest.Inputs.Select(s=>s.Name).ToArray()),
        new("seconds","integer","Step duration in seconds. Maximum total duration is 120 s.",true,1,60),
        new("from","number","Starting value in channel units. Omit for silence.",false,0,10000),
        new("to","number","Optional ramp endpoint.",false,0,10000),
        ..responseRule,new("deadlineMs","integer","Check deadline within this step. Defaults to its end.",false,1,60000)]);
    static Tool CreateExpectationTool()
    {
        // Keep pixel calibration bounds identical to marine_visual_measure.
        var calibration=Find("marine_visual_measure",false)!.Fields
            .Where(f=>f.Key is "preset" or "kind" or "x" or "y" or "width" or "height" or "minimum" or
                "maximum" or "angleFrom" or "angleTo" or "digits" or "decimals" or "dark")
            .Select(f=>f.Key=="kind"?f with {Key="region"}:f);
        return new("criterion","Scheduled observation.",false,[
            Text("kind","Source of evidence. A camera or microphone needs independent permission.",true,"signal","visual","audio"),
            new("startMs","integer","Start offset in milliseconds, inclusive.",true,0,119999),
            new("endMs","integer","End offset in milliseconds, exclusive.",true,1,120000),
            ..responseRule,signal with {Required=false},network,
            Text("metric","Exact visible metric when not selecting a signal."),Text("unit","Exact unit to disambiguate a metric."),
            ..calibration,new("threshold","number","Normalized image threshold or minimum microphone peak.",false,.001,1),
            new("frequencyHz","number","Optional microphone frequency.",false,30,7900)]);
    }
    static Tool[] ProcedureTools()
    {
        var procedure=Text("procedureId","Current plan from marine_procedure_prepare for this run and client.",true);
        return [
            new("marine_procedure_prepare","Prepare a virtual test without moving the cursor or sending anything. Choose one preset, stimuli array, or private replay network. Expectations replace built-in checks. Each check must fit the plan.",false,
                [run,Text("preset","Use a named synthetic sequence.",false,"panel","navigation","power","j1939"),
                new("stimuli","array","One to 24 channel steps, up to 120 seconds total. Use expected and tolerance for value checks."),
                network with {Help="Private replay source from marine_status. Requires lengthMs and expectations."},
                new("startMs","integer","Replay start offset in ms. Default zero.",false,0,int.MaxValue),
                new("lengthMs","integer","Replay length before speed adjustment.",false,1,120000),
                Text("filter","Optional output replay filter, for example pgn=127508."),
                new("edits","array","Optional byte replacements on distinct private replay sequences."),
                new("address","integer","Optional replay source-address change.",false,0,253),
                new("speed","number","Replay speed. Effective length must be at most 120 s.",false,.1,5),
                new("expectations","array","Up to 16 replacement checks. Signal by reference or metric. Visual value by preset or region and pixel bounds. Audio alarm or silence.")]),
            new("marine_procedure_simulate","Test the pinned plan on a virtual decoder. Media and real equipment responses require separate observation. Optional grantId shows exact matches to existing approved output rows. Never sends.",false,
                [run,procedure,Text("grantId","Optional current desktop output grant from marine_output_status. No new approval is created."),
                new("offset","integer","First zero-based output step to match. Requires grantId.",false,0,49999)]),
            new("marine_procedure_evaluate","Evaluate the plan against current authorized inputs without output or cursor movement. Supply startSeconds for replay or endAgoMs for live. Pass streamId for camera or audio checks. Link resultId to an investigation.",false,
                [run,procedure,new("startSeconds","number","Replay offset of procedure start. Defaults to zero.",false,0,315537897600),
                new("endAgoMs","integer","Live plan end relative to newest input. Default zero.",false,0,3600000),
                media[1] with {Required=false}])
        ];
    }
}
