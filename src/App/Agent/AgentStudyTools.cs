namespace Nmea.Diagnostics;

internal static partial class AgentTools
{
    static Tool CreateConditionTool()=>new("condition","One proposed condition.",false,[
        Text("kind","Numeric, missing message, repeated claim or authorized media event.",true,FlightCondition.Kinds),
        network,Text("peer","Other network for a difference."),Text("metric","Numeric metric from marine_signals."),
        Text("unit","Exact unit of the metric."),Text("signal","Signal reference for a specific source."),
        Text("peerSignal","Other signal reference for comparison."),
        new("limit","number","Threshold or size of change. Media levels are normalized 0.001–1.",false,-1e12,1e12),
        new("windowMs","integer","Comparison window or silence period.",false,1,3600000),
        new("holdMs","integer","Minimum sustained duration. Default zero.",false,0,3600000),
        new("hysteresis","number","Additional margin to reset an active threshold.",false,0,1e12),
        new("freshMs","integer","Maximum sample age.",false,1,3600000),
        new("pgn","integer","Required for missing message.",false,1,262143),
        new("address","integer","Source for missing message or claim.",false,0,253),
        new("frequencyHz","integer","Optional frequency for a tone.",false,30,7900)]);
    static Tool[] InvestigationTools()
    {
        Field study=Text("scanId","Opaque scan from marine_correlate. Reuse it to keep the same evidence.",true);
        Field incident=Text("incident","Reference from marine_incidents, marine_correlate or marine_baseline_compare.",true);
        Field investigation=Text("investigation","Reference from marine_investigation.",true);
        Field[] time=[
            new("fromSeconds","number","Replay offset from start, inclusive.",false,0,315537897600),
            new("throughSeconds","number","Replay end offset, inclusive.",false,0,315537897600)];
        return [
            new("marine_topology","Inspect devices, links or changes in a pinned scan. Candidate edges are hypotheses. No private device names or manual notes by default.",false,
                [run,study,Text("view","List one set of observations.",true,"devices","links","changes"),Text("device","Restrict to a node returned by this scan."),..page]),
            new("marine_recurring","Analyze repeated disturbances in indexed history. Repeat identical calls while indexing or analyzing. Use occurrences to inspect the packet evidence for one returned pattern.",false,
                [run,Text("action","Find patterns or page occurrences. Cancel stops the pending history task.",true,"patterns","occurrences","cancel"),
                 Text("pattern","Pattern ID for occurrences."),new("minimum","integer","Minimum events for a pattern. Default two.",false,1,1000),..time,..page]),
            new("marine_search_history","Search completed .marine recordings in the shared UTC replay without moving it. List streams first. Repeat the same request if state is indexing or searching. No path arguments.",false,
                [run,Text("action","List signals and messages, search one key, or cancel your own pending request.",true,"streams","search","trend","cancel"),
                 new("bins","integer","Trend only. Group one numeric stream into up to this many UTC intervals.",false,1,2048),
                 Text("recording","Optional opaque recording from streams."),network,Text("key","Exact key from streams, e.g. metric:battery.voltage."),
                 Text("unit","Exact unit from the stream. Select one if the same metric occurs with multiple units."),
                 new("below","number","Exclusive upper bound in stream units.",false,-1e15,1e15),
                 new("above","number","Exclusive lower bound in stream units.",false,-1e15,1e15),
                 Text("group","Individual hits, episode starts or resumption after a pause.",false,"all","episodes","interruptions"),
                 new("quietMs","integer","Episode separation or required pause.",false,1,3600000),..time,..page]),
            new("marine_monitor_status","Inspect flight recorder coverage, loss, limits and consent boundaries. No monitor control or path access.",false,[run]),
            new("marine_trigger_prepare","Validate an operator-reviewable rule. Desktop stages a proposal only. No devices, arming or sharing changes.",true,
                [run,Text("join","How to combine the conditions.",true,"all","any","sequence"),
                 new("conditions","array","One to eight conditions. Use signal IDs or a metric and unit for numeric checks.",true),
                 new("sequenceMs","integer","Deadline for an ordered sequence.",false,1,3600000),
                 new("cooldownMs","integer","Rule cooldown.",false,0,3600000)]),
            new("marine_correlate","Scan this authorized run independently of playback. Returns a new scanId and ranked incidents. Each new scan replaces the previous snapshot.",false,
                [run,Text("condition","Optional condition reference from marine_status instead of the default baseline."),..time,..page]),
            new("marine_incidents","Page a pinned analysis by scanId or review aggregate event records from the current desktop watch. A watch entry never opens a file.",false,
                [run,study with {Required=false},Text("source","Default scan. Monitor summaries are desktop only.",false,"scan","monitor"),..page]),
            new("marine_incident_evidence","Read the incident's UTC packet references, visible readings, possible explanations and independent checks without seeking.",false,
                [run,study,incident]),
            new("marine_baseline_compare","Compare the pinned scan to the locally selected baseline. No path arguments or baseline writes.",false,
                [run,study,..page]),
            new("marine_investigation","Start a case from one incident, add or revise assessments, or submit reviewed findings to the service record once. Requires control.",true,
                [run,Text("action","Start with a scan and incident. Add observations or link an authorized measurement. Submit only when requested.",true,"start","add","link","submit"),
                 investigation with {Required=false},study with {Required=false},incident with {Required=false},
                 Text("measurementId","Link a current, reliable result from marine_visual_measure or marine_alarm_analyze."),
                 Text("assessment","Operator or agent interpretation. No assessment proves a cause.",false,"pending","consistent","uncertain","ruled_out")]),
            new("marine_report_prepare","Review the structured case, evidence and uncertainties before submitting. No file write or private report access.",false,
                [run,investigation,..page])
        ];
    }
}
