# Explicit connector logging only. Never replace or close WS Pro's output streams.
#
# Helper wrapper used by export_to_desktop.rb. Runs the export block with a log file handle
# (appended to under %LOCALAPPDATA%\...\logs) so nothing is printed to WS Pro's Script Output
# browser. On failure it logs the backtrace and shows one WS Pro message box instead.
require 'fileutils'
module CCTechQuietOutput
  # Opens/creates the log at `path`, yields it to the block, and returns true on success or
  # false on a handled failure. If the log cannot be created, the block is never run, so no
  # export happens without a log. `app` is WSApplication (only message_box is used).
  def self.run(app, path)
    log=nil; error=nil
    begin
      FileUtils.mkdir_p(File.dirname(path))
      log=File.open(path,'a')
      log.sync=true
      log.puts "\n#{Time.now.strftime('%Y-%m-%d %H:%M:%S')} Export action started"
      yield log
      log.puts 'Export action completed; publication status is shown in the desktop connector.'
    rescue StandardError => e
      error=e
      begin
        log.puts "DESKTOP EXPORT FAILED: #{e.class}: #{e.message}" if log
        log.puts e.backtrace.join("\n") if log && e.backtrace
      rescue StandardError
        # The error dialog must still be shown when logging fails.
      end
    ensure
      begin; log.close if log; rescue StandardError; end
    end
    # Report the failure to the user once, with a truncated message and the log location.
    if error
      location=log ? "Log: #{path}" : "Could not create log: #{path}"
      # Handled failures should not trigger the host's HTML exception/output viewer.
      # If its message API itself fails, let WS Pro report that exception.
      app.message_box("Desktop export failed.\n#{error.message[0,900]}\n\n#{location}",'OK','!',false)
      return false
    end
    true
  end
end
