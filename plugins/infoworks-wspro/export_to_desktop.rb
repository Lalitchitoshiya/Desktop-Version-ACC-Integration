# Local Phase 1 action: DOES NOT upload to ACC or modify the WS Pro network.
# Run in WS Pro via Run Ruby Script or add a toolbar action "Inspect in Desktop".
# ACC_DESKTOP_EXE may override the default repository-relative development build.
#
# Entry point: "Publish to ACC" export action run inside InfoWorks WS Pro (embedded Ruby 2.4).
# Flow: find or start the local desktop connector, dump every table of the open network into a
# sectioned CSV in the connector's staging folder, stream that CSV to the connector over loopback
# HTTP, then delete the staging file. The connector (not this script) talks to ACC and only
# uploads after the user confirms Publish in its popup.
# Reads: session.json under %LOCALAPPDATA%\CCTech\AccWaterConnectorDesktop\session-<id>.
# Writes: a temporary <request-id>.csv in plugin-staging and a log file (via CCTechQuietOutput).
require 'net/http'
require 'uri'
require 'json'
require_relative 'csv_values'
require_relative 'quiet_output'
require_relative 'model_context'
require 'securerandom'
require 'fileutils'
require 'fiddle'

# Export logic lives in a module so nothing leaks into WS Pro's global Ruby namespace.
module CCTechDesktopExport
  # Returns the Windows logon session ID of this WS Pro process via kernel32 (Fiddle FFI).
  # The connector writes one session folder per Windows session, so on shared/RDP machines
  # each user only ever talks to their own connector instance.
  def self.windows_session_id
    kernel = Fiddle.dlopen('kernel32.dll')
    function = Fiddle::Function.new(kernel['ProcessIdToSessionId'],
      [Fiddle::TYPE_LONG, Fiddle::TYPE_VOIDP], Fiddle::TYPE_INT)
    value = [0].pack('L')
    raise 'Cannot identify the current Windows session.' if function.call(Process.pid, value) == 0
    value.unpack('L').first
  end

  # Reads the connector's session.json and verifies it before trusting it:
  # - the URL must be plain http on 127.0.0.1 (loopback only, never a remote host),
  # - it must belong to the same Windows session as this process,
  # - the bearer token must be a 64-char hex string.
  # Then pings /desktop/v1/capabilities to prove the connector is alive and accepts the token.
  # Returns [http, token] for reuse by the upload request; raises on any failure.
  def self.connect(session_file, session_id)
    session = JSON.parse(File.read(session_file))
    uri = URI.parse(session.fetch('url'))
    raise 'Invalid desktop session address.' unless uri.scheme == 'http' && uri.host == '127.0.0.1' && uri.path.to_s.empty?
    raise 'The connector belongs to another Windows session.' unless session['windowsSessionId'] == session_id
    token = session.fetch('token')
    raise 'Invalid desktop session credential.' unless token.match?(/\A[0-9A-F]{64}\z/)
    http = Net::HTTP.new(uri.host, uri.port, nil) # Bypass environment proxies.
    http.open_timeout = 3
    http.read_timeout = 120
    request = Net::HTTP::Get.new('/desktop/v1/capabilities')
    request['Authorization'] = "Bearer #{token}"
    response = http.request(request)
    raise 'Desktop session is unavailable.' unless response.code.to_i == 200
    [http, token]
  end

  # Main export routine. `log` is the file handle supplied by CCTechQuietOutput; all user-facing
  # progress goes there instead of WS Pro's Script Output window.
  def self.run(log)
    net = WSApplication.current_network
    raise 'Open a source network in WS Pro before exporting.' if net.nil?
    name = net.model_object.name.to_s
    raise 'Cannot identify the source network name.' if name.strip.empty?
    # Locate this session's connector folder and try to reuse an already-running connector.
    session_id = windows_session_id
    root = File.join(ENV.fetch('LOCALAPPDATA'), 'CCTech', 'AccWaterConnectorDesktop', "session-#{session_id}")
    session_file = File.join(root, 'session.json')
    connection = begin
      connect(session_file, session_id)
    rescue StandardError
      nil
    end
    # No live connector: launch the desktop app (ACC_DESKTOP_EXE or the dev build path) and poll
    # its session file every 0.5 s for up to ~20 s until it answers.
    unless connection
      executable = ENV['ACC_DESKTOP_EXE']
      if executable.to_s.empty?
        executable = File.expand_path('../../connector/src/Connector.Desktop/bin/Debug/net10.0-windows/Connector.Desktop.exe', __dir__)
      end
      raise 'Build/start the desktop connector or set ACC_DESKTOP_EXE to its executable.' unless File.file?(executable)
      # Explicit [executable, argv0] prevents Ruby splitting paths at spaces.
      # Run from the application directory, independent of WS Pro's working directory.
      # Do not let the long-lived child retain WS Pro's temporary Script Output handles.
      # These redirects apply to the child only; parent stdout/stderr remain untouched.
      Process.detach(Process.spawn([executable, executable], :chdir => File.dirname(executable),
        :in => File::NULL, :out => File::NULL, :err => File::NULL, :close_others => true))
      40.times do
        sleep 0.5
        begin
          connection = connect(session_file, session_id)
          break
        rescue StandardError
          # Starting. Never print the local session credential.
        end
      end
      raise 'The desktop connector did not become ready. Check its window and retry.' unless connection
    end
    # Each export gets a unique request ID; the staging CSV is named after it so the connector
    # can match the uploaded bytes to the request.
    request_id = SecureRandom.uuid
    staging = File.join(root, 'plugin-staging')
    FileUtils.mkdir_p(staging)
    export_path = File.join(staging, "#{request_id}.csv")
    rows = 0
    begin
      # Keep sectioned CSV and preserve arrays/structures with versioned encoded cells.
      # Unreadable values abort export rather than silently replacing data with blanks.
      # Model context (units, CRS, datum) is embedded as the first line of the CSV.
      # CSV layout: for each table a '## table=<name>' marker, a header row, then one data row
      # per network object, each prefixed with the table name.
      context=CCTechModelContext.capture(WSApplication)
      File.open(export_path, 'wb') do |file|
        file.puts '## cctech-context='+Base64.strict_encode64(JSON.generate(context))
        net.tables.each do |table|
          field_info = table.fields
          fields = field_info.map(&:name)
          file.puts "## table=#{table.name}"
          file.puts (['table'] + fields).join(',')
          net.row_object_collection(table.name).each do |row|
            values = field_info.map do |field|
              begin
                CCTechCsvValues.encode(field,row[field.name])
              rescue StandardError => e
                raise "Cannot export #{table.name}.#{field.name}: #{e.message}. This export was not sent to the desktop; any existing prepared upload belongs to an earlier request."
              end
            end
            file.puts ([table.name] + values).join(',')
            rows += 1
          end
        end
      end
      # Refuse empty exports and anything above the connector's 64 MiB request limit.
      raise 'The export contains no rows.' if rows == 0
      raise 'Phase 1 accepts exports up to 64 MiB.' if File.size(export_path) > 64 * 1024 * 1024
      version = begin WSApplication.version.to_s rescue 'unknown' end
      # Stream the file to the connector. One retry on transport errors is safe because the
      # request ID is idempotent: the connector returns or recreates the same saved result.
      http, token = connection
      response = nil
      2.times do |attempt|
        begin
          File.open(export_path, 'rb') do |file|
            request = Net::HTTP::Post.new("/desktop/v1/exports/#{request_id}")
            request['Authorization'] = "Bearer #{token}"
            request['Content-Type'] = 'application/octet-stream'
            # Header values are percent-encoded so non-ASCII network names survive HTTP headers.
            { 'X-Network-Name' => name, 'X-Source-Version' => version,
              'X-Client-Instance' => "wspro-#{Process.pid}", 'X-File-Name' => 'network.csv' }.each do |key, value|
              request[key] = URI.encode_www_form_component(value).gsub('+', '%20')
            end
            request.content_length = File.size(export_path)
            request.body_stream = file
            response = http.request(request)
          end
          break
        rescue IOError, SystemCallError, Timeout::Error
          raise if attempt == 1
          sleep 1 # Same ID and bytes: receiver returns/recreates the saved local result.
        end
      end
      raise "Desktop returned HTTP #{response.code}. Check its status and retry." unless response.code.to_i == 200
      # The receipt only confirms local receipt/inspection; ACC publication happens in the app.
      receipt = JSON.parse(response.body)
      log.puts "LOCAL INSPECTION: #{receipt['state']} - #{rows} exported rows. Request #{request_id}."
      log.puts 'Choose the ACC destination in the desktop upload popup. Preparation runs automatically; nothing is uploaded until you confirm Publish.'
      # Always remove the staging CSV, whether the export succeeded or failed.
    ensure
      File.delete(export_path) if File.file?(export_path)
    end
  end
end

# Keep normal output out of WS Pro's embedded Script Output browser.
log_path=File.join(ENV.fetch('LOCALAPPDATA'), 'CCTech', 'AccWaterConnectorDesktop', 'logs', 'export-to-desktop.log')
CCTechQuietOutput.run(WSApplication,log_path) { |log| CCTechDesktopExport.run(log) }
