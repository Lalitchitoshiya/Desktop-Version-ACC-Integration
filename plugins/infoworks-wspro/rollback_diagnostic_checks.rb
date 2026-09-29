require_relative 'typed_import_checks'
require_relative 'inspect_import_target'
app=CCTechImportChecks::App.new('rollback');source='diagnostic fixture'
plan={'mappingVersion'=>'wspro-structured-v3','state'=>'PreflightPassed','blockers'=>[],
'unitsPolicy'=>'Native units and CRS explicitly confirmed for this source and target','sourceSha256'=>Digest::SHA256.hexdigest(source).upcase,
'rows'=>[{'table'=>'wn_node','values'=>{'node_id'=>'N1','x'=>0.0,'y'=>1.0,'z'=>2.0}}]}
ticks=0
result=CCTechTypedImport.run(JSON.generate(plan),source,app,CCTechTargetInspection.identity(app),lambda{|*a|true},lambda{ticks+=1;ticks>3})
raise 'Missing original error' unless result['diagnostics']['originalError'].include?('Cancelled')
raise 'Missing rollback error' unless result['diagnostics']['rollbackError'].include?('Rollback failure')
raise 'Missing observed rows' unless result['diagnostics']['observedTarget']['tables'].find { |t| t['name']=='wn_node' }['rows']==1
raise 'Must remain unknown' unless result['state']=='OutcomeUnknown'
puts 'PASS: original failure, rollback failure and target counts retained without retry'
baseline={'identity'=>{'id'=>1},'errors'=>[],'tables'=>[{'name'=>'wn_node','rows'=>0},{'name'=>'wn_valve_curve','rows'=>6,'curveFingerprint'=>'A'}]}
raise 'Matching baseline rejected' unless CCTechImportInspection.compare(baseline,baseline)['matches']
changed=Marshal.load(Marshal.dump(baseline));changed['tables'][0]['rows']=1
raise 'Residual rows accepted' if CCTechImportInspection.compare(baseline,changed)['matches']
changed=Marshal.load(Marshal.dump(baseline));changed['tables'][1]['curveFingerprint']='B'
raise 'Curve damage accepted' if CCTechImportInspection.compare(baseline,changed)['matches']
puts 'PASS: read-only inspection detects remaining rows and changed curves'

object=Struct.new(:name,:type,:id,:path).new('D6','Geometry',8,'>group>D6')
raise 'Target details missing' unless CCTechImportInspection.describe_object(object).include?('ID 8') && CCTechImportInspection.describe_object(object).include?('>group>D6')
puts 'PASS: inspection distinguishes same-named objects by ID and database path'
