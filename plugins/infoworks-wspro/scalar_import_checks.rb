# Mock-only destination schema checks. No live WSApplication or ACC calls.
#
# Mock test suite for scalar type conversion in typed_import.rb (String, Flag,
# Double, Single, Long, Short, Boolean), unsupported types, schema-change detection,
# read-only field rejection and node/reservoir-before-pipe ordering. Reuses the
# fake network from typed_import_checks.rb; run under WS Pro's Exchange Ruby.
require_relative 'typed_import_checks'
# Scalar schema checks.
module CCTechScalarChecks
  def self.run
    count=0
    check=lambda { |ok,label| raise label unless ok; puts "PASS: #{label}"; count+=1 }
    # Fixture: one node row whose extra fields cover each supported scalar type.
    source='scalar fixture'
    app=CCTechImportChecks::App.new('')
    base={'mappingVersion'=>'wspro-structured-v3','state'=>'PreflightPassed','blockers'=>[],
      'unitsPolicy'=>'Native units and CRS explicitly confirmed for this source and target',
      'sourceSha256'=>Digest::SHA256.hexdigest(source).upcase,
      'rows'=>[{'table'=>'wn_node','values'=>{'node_id'=>'N1','x'=>0.0,'y'=>1.0,'z'=>2.0,
        'asset_id'=>'ABC-001','x_flag'=>'#A','ground_level'=>'4.25','enabled'=>'0','revision'=>'42','small'=>'-12','single_value'=>'0.1'}}]}
    # Add the matching destination field types to the mock wn_node schema.
    additions={'asset_id'=>'String','x_flag'=>'Flag','ground_level'=>'Double','enabled'=>'Boolean','revision'=>'Long','small'=>'Short','single_value'=>'Single'}
    app.current_network.schema['wn_node'].merge!(additions)
    expected=CCTechTargetInspection.identity(app)
    # Validation converts CSV text to the destination types.
    parsed=CCTechTypedImport.validate_plan!(base,source,app,expected).first['values']
    check.call(parsed['asset_id']=='ABC-001' && parsed['x_flag']=='#A','String and Flag fields match directly')
    check.call(parsed['ground_level']==4.25 && parsed['enabled']==false && parsed['revision']==42 && parsed['small']==-12,'Numeric and Boolean fields converted from CSV text')
    check.call(parsed['single_value']==[0.1].pack('f').unpack('f').first,'Single converted to destination precision explicitly')
    # Full run with the preflight schema hash: commit after one trial rollback.
    schema=CCTechTypedImport.schema_hash(app.current_network,base)
    result=CCTechTypedImport.run(JSON.generate(base),source,app,expected,lambda{|*args|true},lambda{false},schema)
    check.call(result['state']=='Committed'&&app.current_network.rollbacks==1,'Automatically matched fields survive read-back and trial rollback')
    # Unsupported destination types must be reported as a compatibility blocker.
    [['WSStructure','object'],['Date','2026-01-01'],['GUID','abc'],['Mystery','1']].each do |type,value|
      app=CCTechImportChecks::App.new('');app.current_network.schema['wn_node'].merge!(additions)
      app.current_network.schema['wn_node']['extra']=type
      plan=Marshal.load(Marshal.dump(base));plan['rows'][0]['values']['extra']=value
      begin
        CCTechTypedImport.validate_plan!(plan,source,app,expected);raise 'Unsupported type passed'
      rescue CCTechTypedImport::CompatibilityError => e
        check.call(e.blockers.any?{|x|x.include?('wn_node.extra')}&&app.current_network.begins==0,"#{type} blocks with field diagnostic before mutation")
      end
    end
    # Out-of-range, malformed and non-finite values must all be refused.
    [['Long','2147483648'],['Short','32768'],['Long','1.2'],['Double','NaN'],['Double','Infinity'],['Double','12oops'],['Single','1e100'],['Single','1e-100'],['Double','1e-999'],['Boolean','maybe']].each do |type,value|
      begin;CCTechTypedImport.convert(value,type);raise 'Invalid scalar passed'
      rescue RuntimeError => e
        check.call(e.message!='Invalid scalar passed',"Reject invalid #{type}: #{value}")
      end
    end
    check.call(CCTechTypedImport.convert('0','Long')==0 && CCTechTypedImport.convert('false','Boolean')==false,'Zero/false values are preserved')
    # Without the extra schema fields, all seven unknown fields are reported at once.
    app=CCTechImportChecks::App.new('')
    begin;CCTechTypedImport.validate_plan!(base,source,app,expected);raise 'Unknown fields passed'
    rescue CCTechTypedImport::CompatibilityError => e
      check.call(e.blockers.length==7 && e.blockers.all?{|x|x.include?('1 rows')},'All unknown fields reported with affected-row counts')
    end
    # A field type change after preflight (schema hash differs) blocks the claim.
    app=CCTechImportChecks::App.new('');app.current_network.schema['wn_node'].merge!(additions)
    changed=CCTechTypedImport.schema_hash(app.current_network,base)
    app.current_network.schema['wn_node']['revision']='Double'
    begin;CCTechTypedImport.run(JSON.generate(base),source,app,expected,lambda{|*args|true},lambda{false},changed);raise 'Schema change passed'
    rescue RuntimeError => e
      check.call(e.message.include?('schema changed')&&app.current_network.begins==0,'Schema change after preflight prevents claim/write')
    end
    # A field the destination refuses to set causes a rollback naming the field.
    app=CCTechImportChecks::App.new('');app.current_network.schema['wn_node'].merge!(additions)
    app.current_network.define_singleton_method(:new_row_object) do |table|
      row=CCTechImportChecks::Row.new(self,table)
      row.define_singleton_method(:[]=) do |field,value|
        raise 'Read only' if field=='asset_id'
        @values[field]=value
      end
      row
    end
    result=CCTechTypedImport.run(JSON.generate(base),source,app,expected,lambda{|*args|true},lambda{false})
    check.call(result['state']=='RolledBack'&&result['message'].include?('wn_node.asset_id'),'Read-only scalar rejection rolls back and names the field')
    # Reservoir plus node referenced by a pipe listed first: nodes still go first.
    app=CCTechImportChecks::App.new('')
    app.current_network.data['wn_reservoir']=[]
    app.current_network.schema['wn_reservoir']={'node_id'=>'String','x'=>'Double','y'=>'Double'}
    plan=Marshal.load(Marshal.dump(base))
    plan['rows']=[{'table'=>'wn_pipe','values'=>{'us_node_id'=>'N1','ds_node_id'=>'R1','link_suffix'=>'1','length'=>10,'diameter'=>100}},
      {'table'=>'wn_reservoir','values'=>{'node_id'=>'R1','x'=>2,'y'=>3}},
      {'table'=>'wn_node','values'=>{'node_id'=>'N1','x'=>0,'y'=>1,'z'=>2}}]
    result=CCTechTypedImport.run(JSON.generate(plan),source,app,expected,lambda{|*args|true},lambda{false})
    check.call(result['state']=='Committed'&&result['rows']==3,'Reservoir scalar fields and pipe references imported nodes first')
    puts "#{count} schema scalar checks passed; no real WS Pro data changed."
  end
end
# Run the checks when this file is loaded.
CCTechScalarChecks.run
