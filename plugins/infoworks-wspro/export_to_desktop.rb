# Local Phase 1 action: DOES NOT upload to ACC or modify the WS Pro network.
# Run in WS Pro via Run Ruby Script or add a toolbar action "Inspect in Desktop".
# ACC_DESKTOP_EXE may override the default repository-relative development build.
require 'net/http'
require 'uri'
require 'json'
require 'securerandom'
require 'fileutils'
require 'fiddle'

module CCTechDesktopExport
  def self.windows_session_id
    kernel = Fiddle.dlopen('kernel32.dll')
    function = Fiddle::Function.new(kernel['ProcessIdToSessionId'],
      [Fiddle::TYPE_LONG, Fiddle::TYPE_VOIDP], Fiddle::TYPE_INT)
    value = [0].pack('L')
    raise 'Cannot identify the current Windows session.' if function.call(Process.pid, value) == 0
    value.unpack('L').first
  end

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

  def self.run
    net = WSApplication.current_network
    raise 'Open a source network in WS Pro before exporting.' if net.nil?
    name = net.model_object.name.to_s
    raise 'Cannot identify the source network name.' if name.strip.empty?
    session_id = windows_session_id
    root = File.join(ENV.fetch('LOCALAPPDATA'), 'CCTech', 'AccWaterConnectorDesktop', "session-#{session_id}")
    session_file = File.join(root, 'session.json')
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
      raise 'Build/start the desktop connector or set ACC_DESKTOP_EXE to its executable.' unless File.file?(executable)
      # Explicit [executable, argv0] prevents Ruby splitting paths at spaces.
      # Run from the application directory, independent of WS Pro's working directory.
      Process.detach(Process.spawn([executable, executable], :chdir => File.dirname(executable)))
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
    request_id = SecureRandom.uuid
    staging = File.join(root, 'plugin-staging')
    FileUtils.mkdir_p(staging)
    export_path = File.join(staging, "#{request_id}.csv")
    rows = 0
    unreadable_fields = 0
    begin
      # Preserve the existing sectioned CSV convention. This normalizes delimiters;
      # it is not a lossless serializer for arbitrary strings or complex fields.
      File.open(export_path, 'wb') do |file|
        net.tables.each do |table|
          fields = table.fields.map(&:name)
          file.puts "## table=#{table.name}"
          file.puts (['table'] + fields).join(',')
          net.row_object_collection(table.name).each do |row|
            values = fields.map do |field|
              value = begin
                row[field]
              rescue StandardError
                unreadable_fields += 1
                nil
              end
              value.nil? ? '' : value.to_s.gsub(',', ';').gsub(/[\r\n]/, ' ')
            end
            file.puts ([table.name] + values).join(',')
            rows += 1
          end
        end
      end
      raise 'The export contains no rows.' if rows == 0
      raise 'Phase 1 accepts exports up to 64 MiB.' if File.size(export_path) > 64 * 1024 * 1024
      version = begin WSApplication.version.to_s rescue 'unknown' end
      http, token = connection
      response = nil
      2.times do |attempt|
        begin
          File.open(export_path, 'rb') do |file|
            request = Net::HTTP::Post.new("/desktop/v1/exports/#{request_id}")
            request['Authorization'] = "Bearer #{token}"
            request['Content-Type'] = 'application/octet-stream'
            request['X-Unreadable-Fields'] = unreadable_fields.to_s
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
      receipt = JSON.parse(response.body)
      puts "LOCAL INSPECTION: #{receipt['state']} - #{rows} exported rows. Request #{request_id}."
      puts "Warning: #{unreadable_fields} field value(s) could not be read." if unreadable_fields > 0
      puts 'Choose the ACC destination in the desktop upload popup. Preparation runs automatically; nothing is uploaded until you confirm Publish.'
    ensure
      File.delete(export_path) if File.file?(export_path)
    end
  end
end

begin
  CCTechDesktopExport.run
rescue StandardError => e
  puts "DESKTOP EXPORT FAILED: #{e.message}"
  raise
end
