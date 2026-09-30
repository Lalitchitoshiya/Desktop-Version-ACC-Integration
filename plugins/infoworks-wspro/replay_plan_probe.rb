# Diagnostic only: replays a recorded import plan in the active network WITHOUT the
# desktop connector (no claim, no HTTP). Use a disposable EMPTY network only.
# On success it commits into that network; close it without saving afterwards.
#
# Run manually from WS Pro to reproduce a failed import offline: it reads the saved plan
# and source.csv of one request from the connector's journal/download folders and runs
# CCTechTypedImport directly. Writes replay-plan-probe.json with the result diagnostics.
require 'json'
require_relative 'typed_import'

module CCTechReplayPlanProbe
  # Hard-coded request and session folder of the run being investigated; edit as needed.
  REQUEST_ID = 'c1444187-d329-4150-a198-0e321d008797' # D8 -> D9 OutcomeUnknown run
  ROOT = File.join(ENV['LOCALAPPDATA'].to_s.tr('\\', '/'), 'CCTech', 'AccWaterConnectorDesktop', 'session-1')

  # Loads the recorded plan and source, refuses the original target, runs the import.
  def self.run(app)
    journal = JSON.parse(File.read(File.join(ROOT, 'imports', "#{REQUEST_ID}.json"), encoding: 'bom|utf-8'))
    source_path = Dir.glob(File.join(ROOT, 'downloads', REQUEST_ID, '*', 'source.csv')).first
    raise 'Recorded source.csv not found' unless source_path
    # Guard: never replay into the network that already has an unresolved import.
    expected = CCTechTargetInspection.identity(app)
    raise 'This is the original D9 target; use a new empty network' if expected == journal['target']
    # Claim always granted and never cancelled: this bypasses the connector on purpose.
    result = CCTechTypedImport.run(journal.fetch('planJson'), File.binread(source_path), app, expected, ->(*_) { true }, -> { false })
    # Print where and why a failed run stopped (pass, row, stage, table, field).
    d = result['diagnostics'] || {}
    puts "REPLAY state=#{result['state']}: #{result['message']}"
    puts "REPLAY created=#{result['created']} reused=#{result['reused']}" if result['state'] == 'Committed'
    puts "REPLAY failure pass=#{d['pass']} row=#{d['rowIndex']} stage=#{d['stage']} table=#{d['table']} key=#{d['key']} field=#{d['field']} elapsed=#{d['elapsedSeconds']}s" unless d.empty?
    puts "REPLAY error=#{d['originalError']} rollback=#{d['rollbackError']}" unless d.empty?
    path = File.join(ENV['LOCALAPPDATA'].to_s, 'CCTech', 'AccWaterConnectorDesktop', 'replay-plan-probe.json')
    File.write(path, JSON.pretty_generate(result))
    puts "REPLAY report saved to #{path}. This was a diagnostic, not a connector import; close the network without saving."
  end
end

# Runs only inside WS Pro.
CCTechReplayPlanProbe.run(WSApplication) if defined?(WSApplication) && WSApplication.respond_to?(:current_network)
