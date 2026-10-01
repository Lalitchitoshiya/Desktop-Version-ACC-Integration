# Desktop Phase 3 Step 6: source-bound typed import after explicit native confirmation.
#
# Entry point for 'Load from ACC'. Run this from the WS Pro UI (Run Ruby Script)
# with a new, EMPTY target network open. It finds or starts the local desktop connector,
# hands the request over via loopback HTTP (/desktop/v1/...), answers the connector's
# target-emptiness checks and drives CCTechImportWorker until the import finishes.
# Reads: %LOCALAPPDATA%/CCTech/AccWaterConnectorDesktop/session-<id>/session.json.
# Writes: wspro-capabilities.json in that folder; network rows only through the worker.
require 'net/http'
require 'uri'
require 'json'
require 'securerandom'
require 'fileutils'
require 'fiddle'
require_relative 'target_inspection'
require_relative 'import_worker'
require_relative 'model_context'

# Namespace for the Load-from-ACC entry script.
module CCTechDesktopRetrieval
  # Returns the Windows session (logon) ID of this WS Pro process. The connector is bound
  # to one session, so we only talk to a connector running for the same logged-in user.
  def self.windows_session_id
    kernel = Fiddle.dlopen('kernel32.dll')
    function = Fiddle::Function.new(kernel['ProcessIdToSessionId'],
      [Fiddle::TYPE_LONG, Fiddle::TYPE_VOIDP], Fiddle::TYPE_INT)
    value = [0].pack('L')
    raise 'Cannot identify the current Windows session.' if function.call(Process.pid, value) == 0
    value.unpack('L').first
  end

  # Reads the connector's session file and verifies it before trusting it: loopback-only
  # address, same Windows session, well-formed bearer token. Then asks the connector for
  # its capabilities. Returns [http, token, capabilities] or raises.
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
    [http, token, JSON.parse(response.body)]
  end

  # Main flow: validate target network, connect (or launch) the connector, send the
  # owner-bound handoff intent, then poll target checks and the import job until done.
  def self.run
    net = WSApplication.current_network
    raise 'Open a new empty target network in WS Pro before running Load from ACC.' if net.nil?
    name = net.model_object.name.to_s
    raise 'Cannot identify the target network name.' if name.strip.empty?
    # Per-session folder where the connector publishes its address/token and journals.
    session_id = windows_session_id
    root = File.join(ENV.fetch('LOCALAPPDATA'), 'CCTech', 'AccWaterConnectorDesktop', "session-#{session_id}")
    session_file = File.join(root, 'session.json')
    # Reuse an already-running connector if possible; otherwise launch it below.
    connection = begin
      connect(session_file, session_id)
    rescue StandardError
      nil
    end
    unless connection
      executable = ENV['ACC_DESKTOP_EXE']
      if executable.to_s.empty?
        executable = File.expand_path('../../connector/src/Connector.Desktop/bin/Debug/net10.0-windows/Connector.Desktop.exe', __dir__)
      end
      raise 'Build the desktop connector or set ACC_DESKTOP_EXE to its executable.' unless File.file?(executable)
      # Do not let the long-lived child retain WS Pro's temporary Script Output handles.
      # These redirects apply to the child only; parent stdout/stderr remain untouched.
      Process.detach(Process.spawn([executable, executable], :chdir => File.dirname(executable),
        :in => File::NULL, :out => File::NULL, :err => File::NULL, :close_others => true))
      # Wait up to ~20 seconds for the new connector to write its session file.
      40.times do
        sleep 0.5
        begin
          connection = connect(session_file, session_id)
          break
        rescue StandardError
          # Starting. Do not print the local session credential.
        end
      end
      raise 'Desktop is unavailable. Close any older connector, then run this script again.' unless connection
    end
    # Refuse to proceed with an older connector build that lacks the import protocol.
    http, token, capabilities = connection
    unless capabilities['retrievalHandoff'] == true && capabilities['retrievalTargetCheck'] == true && capabilities['retrievalImportProtocol'] == true
      raise 'This connector build does not support Load from ACC handoff. Close it and use the updated desktop executable.'
    end
    # Build the handoff intent. requestId + clientInstanceId bind every later call to this
    # one script run (the 'owner'); initialTarget is a read-only snapshot of the target.
    request_id = SecureRandom.uuid
    # This handle identifies this invocation only. It is NOT stable database identity.
    # InitialTarget supplies stable identity and complete table counts; no transactions or writes.
    intent = {
      'requestId' => request_id,
      'clientInstanceId' => "wspro-#{Process.pid}-#{SecureRandom.uuid}",
      'processId' => Process.pid, 'windowsSessionId' => session_id,
      'networkName' => name, 'targetHandle' => "ruby-object-#{net.object_id}",
      'sourceToolVersion' => (begin WSApplication.version.to_s rescue 'unknown' end),
      'initialTarget' => CCTechTargetInspection.snapshot(WSApplication)
    }
    # Read-only capability report for installed WS Pro; no guessed refresh calls.
    diagnostics={'target'=>intent['initialTarget'],
      'applicationMethods'=>WSApplication.methods.map(&:to_s).grep(/refresh|redraw|zoom|coord|project/i),
      'networkMethods'=>net.methods.map(&:to_s).grep(/refresh|redraw|zoom|coord|project/i)}
    File.write(File.join(root,'wspro-capabilities.json'),JSON.generate(diagnostics))
    # Send the handoff. One retry on transport errors; the same requestId makes it safe.
    body = JSON.generate(intent)
    response = nil
    2.times do |attempt|
      begin
        request = Net::HTTP::Post.new("/desktop/v1/retrievals/#{request_id}")
        request['Authorization'] = "Bearer #{token}"
        request['Content-Type'] = 'application/json'
        request.body = body
        response = http.request(request)
        break
      rescue IOError, SystemCallError, Timeout::Error
        raise if attempt == 1
        sleep 1
      end
    end
    unless response.code.to_i == 200
      detail = begin JSON.parse(response.body)['message'].to_s rescue 'Check the connector status.' end
      raise "Desktop returned HTTP #{response.code}: #{detail}"
    end
    # The receipt must echo our request and show nothing imported/verified yet.
    receipt = JSON.parse(response.body)
    unless receipt['intent']['requestId'] == request_id && ['HandoffOnly', 'PublicationSelected', 'Downloaded'].include?(receipt['state']) &&
           receipt['importEnabled'] == false && receipt['targetVerified'] == false
      raise 'Unexpected desktop handoff response. No import was performed.'
    end
    puts "LOAD FROM ACC: desktop handoff received for '#{name}'. Request #{request_id}."
    puts 'Choose a publication and version in the desktop popup, then click Open in WS Pro. Download, validation and target checks run automatically.'
    puts 'Keep this action running while the connector opens the model. Supply units/coordinate context when requested. Rows change only after final import confirmation.'
    # Polling loop. Each pass: (1) answer any new target-check challenge with a fresh live
    # snapshot so the connector can confirm the network is still empty and unchanged,
    # (2) let the worker advance the import job. Ends when the connector says finished
    # or the worker reports a final state.
    handled = nil
    worker=CCTechImportWorker.new(http,token,request_id,intent['clientInstanceId'],WSApplication,root)
    outcome=nil
    loop do
      poll = Net::HTTP::Get.new("/desktop/v1/retrievals/#{request_id}/target-check")
      poll['Authorization'] = "Bearer #{token}"
      poll['X-Client-Instance'] = intent['clientInstanceId']
      answer = http.request(poll)
      raise 'Desktop target check is unavailable. Close the request and run again.' unless answer.code.to_i == 200
      status = JSON.parse(answer.body)
      break if status['finished'] == true
      # Answer each challenge once (tracked by checkId) with a new snapshot plus model
      # context (units/coordinates) captured right now, not a cached one.
      challenge = status['challenge']
      if challenge && challenge['checkId'] != handled
        snapshot = CCTechTargetInspection.snapshot(WSApplication)
        snapshot['context']=CCTechModelContext.capture(WSApplication)
        snapshot['errors'].each { |diagnostic| puts diagnostic }
        report = Net::HTTP::Post.new("/desktop/v1/retrievals/#{request_id}/target-check")
        report['Authorization'] = "Bearer #{token}"
        report['X-Client-Instance'] = intent['clientInstanceId']
        report['Content-Type'] = 'application/json'
        report.body = JSON.generate({'checkId'=>challenge['checkId'], 'downloadId'=>challenge['downloadId'], 'snapshot'=>snapshot})
        posted = http.request(report)
        raise 'Desktop rejected the target check. Close the request and retry.' unless posted.code.to_i == 200
        handled = challenge['checkId']
      end
      # Preflight / claim / transaction work happens inside the worker.
      outcome=worker.tick
      break if outcome
      sleep 0.5
    end
    puts(outcome ? "Load from ACC completed with state: #{outcome}." : 'Load from ACC action ended. Check the connector journal before retrying; do not repeat an unresolved import.')
  end
end

# Script entry: run and print a clear failure line to WS Pro's output before re-raising.
begin
  CCTechDesktopRetrieval.run
rescue StandardError => e
  puts "LOAD FROM ACC FAILED: #{e.message}"
  raise
end
