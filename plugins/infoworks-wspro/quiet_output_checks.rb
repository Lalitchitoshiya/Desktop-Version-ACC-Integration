# Developer self-test for quiet_output.rb (not part of the user workflow). Runs
# CCTechQuietOutput against a mock app and temporary log folder, and checks that WS Pro's
# stdout/stderr are never written to or replaced, that success shows no dialog, that a
# failure is logged and shown once, and that an uncreatable log blocks execution.
# Writes only to a temp directory (kept afterwards as evidence); prints a pass count.
require_relative 'quiet_output'
require 'tmpdir'
require 'stringio'
module CCTechQuietOutputChecks
  # Mock WSApplication that records message_box calls instead of showing dialogs.
  App=Struct.new(:messages) do
    def message_box(*args); messages << args; end
  end
  # Runs all checks; `check` raises on the first failed assertion and counts passes.
  def self.run
    out=$stdout; err=$stderr
    host_out=StringIO.new; host_err=StringIO.new
    app=App.new([]); count=0
    check=lambda { |ok,msg| raise msg unless ok; count+=1 }
    root=Dir.mktmpdir('quiet-output-') # Preserve mock log evidence.
    begin
      # Scenario 1: successful export - silent host streams, no dialog, log has the output.
      path=File.join(root,'logs','export.log')
      begin
        $stdout=host_out; $stderr=host_err
        result=CCTechQuietOutput.run(app,path) { |log| check.call($stdout.equal?(host_out) && $stderr.equal?(host_err), 'Host streams must remain unchanged during execution'); log.puts 'handoff fixture'; log.puts 'warning fixture' }
        check.call(result && app.messages.empty?, 'Successful export should not show a dialog')
        check.call(host_out.string.empty? && host_err.string.empty?, 'Host streams must stay silent')
        check.call($stdout.equal?(host_out) && $stderr.equal?(host_err), 'Host streams must be restored')
        check.call(File.read(path).include?('handoff fixture') && File.read(path).include?('warning fixture'), 'Log must preserve both output streams')
        # Scenario 2: failing export - exactly one dialog and a logged failure.
        result=CCTechQuietOutput.run(app,path) { |log| check.call($stdout.equal?(host_out) && $stderr.equal?(host_err), 'Host streams must remain unchanged before failure'); raise 'fixture failure' }
        check.call(!result && app.messages.length==1 && app.messages[0][0].include?('fixture failure'), 'Failure needs one visible dialog')
        check.call(File.read(path).include?('DESKTOP EXPORT FAILED'), 'Failure must be logged')
        check.call($stdout.equal?(host_out) && $stderr.equal?(host_err) && host_out.string.empty? && host_err.string.empty?, 'Failure must restore streams without host output')
        # Scenario 3: log path under a regular file cannot be created - block must not run.
        blocked=File.join(root,'blocked'); File.write(blocked,'file')
        executed=false
        result=CCTechQuietOutput.run(app,File.join(blocked,'log')) { executed=true }
        check.call(!result && !executed && app.messages.length==2, 'Log creation failure must be visible and prevent unlogged execution')
      # Always restore the real stdout/stderr, even if a check fails.
      ensure
        $stdout=out; $stderr=err
      end
    end
    puts "#{count} quiet-output checks passed; mock UI only."
  end
end
CCTechQuietOutputChecks.run
