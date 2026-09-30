# Read-only inspection after an uncertain import. Never rolls back, commits or clears journals.
#
# Diagnostic tool run manually from WS Pro when an import ended as OutcomeUnknown. It
# compares the active network with the baseline snapshot taken before the import, to show
# whether rows were left behind or curves changed. Reads the connector's import journals
# and receipts; writes only a JSON report under diagnostics/. Does not unblock a retry.
require 'json'
require 'fileutils'
require 'fiddle'
load File.join(__dir__,'target_inspection.rb')
# Read-only comparison of a network against an import's pre-import baseline.
module CCTechImportInspection
  # Compares baseline vs current snapshot: same target identity, same table set, same row
  # counts and, for tables that already had rows (curves), the same content fingerprint.
  def self.compare(baseline,current)
    return {'matches'=>false,'issues'=>['Target identity changed or inspection failed']} unless baseline && current &&
      baseline['identity']==current['identity'] && current['errors'].is_a?(Array) && current['errors'].empty?
    expected=baseline.fetch('tables'); actual=current.fetch('tables'); issues=[]
    issues << 'Table schema changed' unless expected.map { |t| t['name'] }.sort==actual.map { |t| t['name'] }.sort
    expected.each do |old|
      now=actual.find { |t| t['name']==old['name'] }
      if !now || now['rows']!=old['rows']
        issues << "#{old['name']}: expected #{old['rows']} rows, observed #{now ? now['rows'] : 'unavailable'}"
      elsif old['rows'].to_i>0
        issues << "#{old['name']}: original curve contents changed or fingerprint unavailable" unless old['curveFingerprint'] && old['curveFingerprint']==now['curveFingerprint']
      end
    end
    {'matches'=>issues.empty?,'issues'=>issues}
  end
  # Human-readable description of a model object; name, type, ID and path tell apart
  # objects that share a name.
  def self.describe_object(object)
    return 'Object not found in current database' unless object
    "#{object.name} [#{object.type}, ID #{object.id}] / #{object.path}"
  rescue StandardError => e
    'Object details unavailable: '+e.message.to_s[0,200]
  end
  # Finds unresolved (OutcomeUnknown) journals for this Windows session, compares the
  # ones for the active network, lists ones for other networks, and shows a summary.
  def self.run(app)
    # Locate this session's connector folder (same scheme as open_from_acc.rb).
    kernel=Fiddle.dlopen('kernel32.dll')
    fn=Fiddle::Function.new(kernel['ProcessIdToSessionId'],[Fiddle::TYPE_LONG,Fiddle::TYPE_VOIDP],Fiddle::TYPE_INT)
    session=[0].pack('L');raise 'Cannot identify Windows session' if fn.call(Process.pid,session)==0
    root=File.join(ENV.fetch('LOCALAPPDATA'),'CCTech','AccWaterConnectorDesktop',"session-#{session.unpack('L').first}")
    current=CCTechTargetInspection.snapshot(app)
    active_description=describe_object(app.current_network.model_object)
    results=[]; other_targets=[]
    # Each journal records the target identity; only the matching one can be compared.
    Dir.glob(File.join(root,'imports','*.json')).each do |path|
      job=JSON.parse(File.read(path))
      next unless job['state']=='OutcomeUnknown'
      # Journal for another network: in the same database, describe it by type and ID.
      unless job['target']==current['identity']
        target=job['target']
        if target && current['identity'] && target['databaseGuid']==current['identity']['databaseGuid']
          description=begin
            describe_object(app.current_database.model_object_from_type_and_id(target['networkType'],target['networkId']))
          rescue StandardError => e
            "#{target['networkType']} ID #{target['networkId']}: lookup unavailable (#{e.message.to_s[0,160]})"
          end
          other_targets << {'requestId'=>job['requestId'],'target'=>target,'description'=>description}
        end
        next
      end
      id=job.fetch('requestId');raise 'Invalid request ID' unless id =~ /\A[0-9a-f-]{36}\z/i
      receipt=JSON.parse(File.read(File.join(root,'retrievals',id+'.json')))
      results << {'requestId'=>id,'state'=>job['state'],'comparison'=>compare(receipt.fetch('intent')['initialTarget'],current)}
    end
    # Save the full report, then show a short summary in a WS Pro message box.
    report={'checkedAt'=>Time.now.utc.to_s,'target'=>current,'activeObject'=>active_description,'otherUnresolvedTargets'=>other_targets,'requests'=>results,'readOnly'=>true,
      'notice'=>'No model data or import journals changed. A baseline match does not recover the original error or authorize retry.'}
    folder=File.join(root,'diagnostics');FileUtils.mkdir_p(folder)
    path=File.join(folder,'import-target-'+Time.now.strftime('%Y%m%d-%H%M%S')+'.json')
    File.open(path,'wb') { |f| f.write(JSON.pretty_generate(report)) }
    summary=results.empty? ? 'No unresolved import journal matched this active target.' : results.map { |r| r['requestId']+': '+(r['comparison']['matches'] ? 'Current target counts and original curve fingerprints match the baseline.' : r['comparison']['issues'].join('; ')) }.join("\n")
    if results.empty? && !other_targets.empty?
      summary += "\nThe unresolved import belongs to:\n"+other_targets.map { |t| t['description'] }.join("\n")
      summary += "\nActivate that object in a GeoPlan window before inspecting. A matching name alone does not identify it."
    end
    app.message_box("Read-only inspection complete.\nActive: "+active_description+"\n\n"+summary+"\n\nNo changes made; retry remains blocked.\nReport: "+path,'OK','!',false)
    report
  end
end
# Runs only inside WS Pro; when loaded by tests it just defines the module.
CCTechImportInspection.run(WSApplication) if defined?(WSApplication)
