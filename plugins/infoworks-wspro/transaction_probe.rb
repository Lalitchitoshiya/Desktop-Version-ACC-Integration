# Diagnostic only: finds which in-loop operation ends a WS Pro UI transaction.
# Run in a disposable EMPTY network. Every trial is rolled back; nothing is committed.
#
# Run manually from the WS Pro UI. It adds 40 test nodes per pass inside a transaction,
# doing different work between rows, and rolls back, to see which operation ends the
# transaction. Finding: Ruby GC while a transaction is open ends it, so the importer pauses
# GC. Writes transaction-probe.json under %LOCALAPPDATA%/CCTech/AccWaterConnectorDesktop.
require 'json'
require 'net/http'
require 'socket'
require_relative 'target_inspection'

# Collection of transaction trials; see run for the list.
module CCTechTransactionProbe
  ROWS = 40

  # Number of nodes currently in the network (should be 0 after each rollback).
  def self.node_count(net)
    net.row_objects('wn_node').length
  end

  # Creates one throw-away node row inside the open transaction.
  def self.add_node(net, trial, i)
    row = net.new_row_object('wn_node')
    raise 'Could not create target row' if row.nil?
    row['node_id'] = "p#{trial[0, 20]}_#{i}"; row['x'] = i.to_f; row['y'] = 0.0; row['z'] = 0.0
    row.write
  end

  # A local HTTP round-trip mirrors the importer's per-row cancellation poll.
  def self.local_server
    server = TCPServer.new('127.0.0.1', 0)
    Thread.new do
      loop do
        client = server.accept
        while (line = client.gets) && line != "\r\n"; end
        client.write("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 4\r\nConnection: keep-alive\r\n\r\nnull")
        client.close
      end
    end
    server.addr[1]
  end

  # Runs one trial: passes x (begin, add ROWS nodes calling between_rows, rollback).
  # On failure it records where it broke and tries to roll back. Optionally pauses GC.
  def self.trial(net, name, passes, gc_paused = false, &between_rows)
    created = 0; pass = 0
    passes.times do |p|
      pass = p
      # Collect garbage now, then keep GC off for the whole open transaction.
      if gc_paused
        GC.start; GC.disable
      end
      net.transaction_begin
      ROWS.times do |i|
        add_node(net, name, i); created += 1
        between_rows.call if between_rows
      end
      # Rollback must leave zero rows; otherwise the transaction had already ended.
      net.transaction_rollback
      raise "Rows remained after rollback (#{node_count(net)})" unless node_count(net) == 0
    end
    {'trial'=>name, 'ok'=>true}
  # Record the failure details and try to clean up what the failed trial wrote.
  rescue StandardError => e
    result = {'trial'=>name, 'ok'=>false, 'pass'=>pass, 'rowsCreatedBeforeFailure'=>created, 'error'=>"#{e.class}: #{e.message}"}
    begin
      net.transaction_rollback
      result['rollback'] = 'ok'
    rescue StandardError => rb
      result['rollback'] = "#{rb.class}: #{rb.message}"
    end
    result['rowsAfter'] = node_count(net)
    result
  ensure
    GC.enable if gc_paused
  end

  # Checks the network is empty, runs every trial, stops if rows are left, saves a report.
  def self.run(app)
    net = app.current_network
    raise 'Open a disposable network first' if net.nil?
    snapshot = CCTechTargetInspection.snapshot(app)
    # Curve tables may be pre-populated in an empty network, so they are ignored here.
    populated = snapshot['tables'].reject { |t| t['rows'] == 0 || CCTechTargetInspection::CURVE_TABLES.include?(t['name']) }
    raise "Probe needs an EMPTY network; found #{populated.map { |t| "#{t['name']}=#{t['rows']}" }.join(', ')}" unless populated.empty? && snapshot['errors'].empty?
    port = local_server
    http = Net::HTTP.new('127.0.0.1', port); http.start
    # Each trial: [name, passes, between-rows hook, pause GC?].
    trials = [
      ['plain', 1, nil],
      ['two_passes', 2, nil],
      ['identity_each_row', 1, -> { CCTechTargetInspection.identity(app) }],
      ['sleep_each_row', 1, -> { sleep 0.05 }],
      ['http_each_row', 1, -> { http.request(Net::HTTP::Get.new('/probe')).body }],
      ['importer_like', 2, -> { http.request(Net::HTTP::Get.new('/probe')).body; CCTechTargetInspection.identity(app) }],
      # Garbage collection of discarded network wrappers is the current suspect.
      ['gc_each_row', 1, -> { GC.start }],
      ['discard_wrapper_then_gc', 1, -> { app.current_network; GC.start }],
      # The importer fix: collect before the transaction, keep GC paused inside it.
      ['fix_importer_like_gc_paused', 2, -> { http.request(Net::HTTP::Get.new('/probe')).body; CCTechTargetInspection.identity(app); 20_000.times { 'x' * 20 } }, true]
    ]
    # A failed trial that leaves rows behind makes later results meaningless, so stop.
    results = []
    trials.each do |name, passes, hook, gc_paused|
      r = trial(net, name, passes, gc_paused || false, &hook)
      results << r
      puts(r['ok'] ? "PROBE #{name}: OK" : "PROBE #{name}: FAILED at pass #{r['pass']} after #{r['rowsCreatedBeforeFailure']} rows - #{r['error']} (rollback: #{r['rollback']}, rows now #{r['rowsAfter']})")
      if !r['ok'] && r['rowsAfter'] != 0
        puts 'PROBE STOPPED: rows remain in this network. Do not save it; close without saving.'
        break
      end
    end
    path = File.join(ENV['LOCALAPPDATA'].to_s, 'CCTech', 'AccWaterConnectorDesktop', 'transaction-probe.json')
    File.write(path, JSON.pretty_generate({'wsproVersion'=>(WSApplication.version rescue nil), 'ruby'=>RUBY_VERSION, 'results'=>results}))
    puts "PROBE report saved to #{path}. Nothing was committed; close the network without saving."
  ensure
    http.finish if http && http.started?
  end
end

# Runs only inside WS Pro.
CCTechTransactionProbe.run(WSApplication) if defined?(WSApplication) && WSApplication.respond_to?(:current_network)
